using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed class SidebarSettleUndoReceipt
{
    internal SidebarSettleUndoReceipt(ThreadRecord thread, ThreadUiState previous, ThreadUiState settled,
        string token, string revision, string? projectSettings, string? settledOrder,
        (string Id, long? Rank, long Pinned, long Settled, long Archived, string? Snooze)[]? shelf)
    {
        Thread = thread;
        Previous = previous;
        Settled = settled;
        Token = token;
        Revision = revision;
        ProjectSettings = projectSettings;
        SettledOrder = settledOrder;
        Shelf = shelf;
    }

    internal ThreadRecord Thread { get; }
    internal string Token { get; }
    internal string Revision { get; }
    internal string? ProjectSettings { get; }
    internal string? SettledOrder { get; }
    internal (string Id, long? Rank, long Pinned, long Settled, long Archived, string? Snooze)[]? Shelf { get; }
    public ThreadUiState Previous { get; }
    public ThreadUiState Settled { get; }
}

public sealed class SidebarUnpinUndoReceipt
{
    internal SidebarUnpinUndoReceipt(SidebarSettleUndoReceipt capability) => Capability = capability;
    internal SidebarSettleUndoReceipt Capability { get; }
    public ThreadUiState Unpinned => Capability.Settled;
}

public sealed partial class SqliteOrchestrationEngine
{
    public const int PassiveSettleShelfCapacity = 512;

    private const string InvalidatePassiveSettleReceiptSchema = """
        CREATE TRIGGER IF NOT EXISTS passive_sidebar_settle_token_update AFTER UPDATE ON thread_ui_state
        BEGIN
            DELETE FROM app_settings WHERE key = 'sidebar.passiveSettleReceipt:' || NEW.thread_id;
        END;
        CREATE TRIGGER IF NOT EXISTS passive_sidebar_settle_token_insert AFTER INSERT ON thread_ui_state
        BEGIN
            DELETE FROM app_settings WHERE key = 'sidebar.passiveSettleReceipt:' || NEW.thread_id;
        END;
        CREATE TRIGGER IF NOT EXISTS passive_sidebar_settle_token_delete AFTER DELETE ON thread_ui_state
        BEGIN
            DELETE FROM app_settings WHERE key = 'sidebar.passiveSettleReceipt:' || OLD.thread_id;
        END;
        """;

    private static string PassiveSettleReceiptKey(string threadId) => "sidebar.passiveSettleReceipt:" + threadId;

    public SidebarSettleUndoReceipt? TrySettleSidebarThreadWithUndo(ThreadRecord thread, ThreadUiState expected, DateTimeOffset now)
    {
        if (thread.IsSettled || expected.IsSettled || expected.IsArchived || expected.WorktreePath is not null ||
            expected.IsPinned != thread.IsPinned || expected.IsPinned && expected.SortIndex is null ||
            (!expected.IsPinned && expected.SnoozedUntil is null) || expected.SnoozedUntil <= now ||
            thread.LocalSideChatParentId is not null || thread.ImportedConversation is not null ||
            thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                ThreadStatus.Failed or ThreadStatus.Cancelled)) return null;

        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            var current = ObservePassiveSettleRow(connection, tx, thread, expected);
            if (current is not { } before) return null;
            // Install lazily only for a supported persistent action, with no
            // schema version bump. Generic writes (including older clients)
            // invalidate the capability even on byte-for-byte/equal-clock ABA.
            using var generation = connection.CreateCommand();
            generation.Transaction = tx;
            generation.CommandText = InvalidatePassiveSettleReceiptSchema;
            generation.ExecuteNonQuery();
            var token = Guid.NewGuid().ToString("N");
            var settled = expected with { IsPinned = false, IsSettled = true, SnoozedUntil = null, SettledAt = now };
            WriteThreadUiState(connection, tx, thread.ThreadId, settled);
            if (ReadPassiveSettleShelf(connection, tx, thread.ProjectId) is not { } shelf ||
                !shelf.Any(row => row.Id == thread.ThreadId)) return null;
            // Write only after our own lifecycle mutation has triggered the
            // invalidation, but keep both changes within this same lock.
            generation.CommandText = "INSERT INTO app_settings (key,value) VALUES ($key,$token);";
            generation.Parameters.AddWithValue("$key", PassiveSettleReceiptKey(thread.ThreadId));
            generation.Parameters.AddWithValue("$token", token);
            if (generation.ExecuteNonQuery() != 1) return null;
            tx.Commit();
            return new(thread, expected, settled, token, before.Revision, before.Settings, before.SettledOrder, shelf);
        }
    }

    public SidebarUnpinUndoReceipt? TryUnpinSidebarThreadWithUndo(ThreadRecord thread, ThreadUiState expected) =>
        TryUnpinSidebarThreadWithUndo(thread, expected, snoozeClock: null);

    public SidebarUnpinUndoReceipt? TryUnpinSnoozedSidebarThreadWithUndo(ThreadRecord thread, ThreadUiState expected,
        TimeProvider? clock = null) =>
        TryUnpinSidebarThreadWithUndo(thread, expected, clock ?? TimeProvider.System);

    private SidebarUnpinUndoReceipt? TryUnpinSidebarThreadWithUndo(ThreadRecord thread, ThreadUiState expected,
        TimeProvider? snoozeClock)
    {
        if (!thread.IsPinned || !expected.IsPinned || thread.IsSettled || expected.IsSettled || expected.IsArchived ||
            expected.WorktreePath is not null ||
            (snoozeClock is null ? expected.SnoozedUntil is not null : !HasLiveUnpinSnooze(expected, snoozeClock)) ||
            thread.LocalSideChatParentId is not null || thread.ImportedConversation is not null ||
            thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                ThreadStatus.Failed or ThreadStatus.Cancelled)) return null;

        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            var current = ObservePassiveSettleRow(connection, tx, thread, expected);
            if (current is not { } before) return null;
            // Unpin and settle are mutually exclusive lifecycle writes, so they
            // share the existing invalidation trigger and capability slot.
            using var generation = connection.CreateCommand();
            generation.Transaction = tx;
            generation.CommandText = InvalidatePassiveSettleReceiptSchema;
            generation.ExecuteNonQuery();
            var token = Guid.NewGuid().ToString("N");
            var unpinned = expected with { IsPinned = false };
            WriteThreadUiState(connection, tx, thread.ThreadId, unpinned);
            // Write only after our own lifecycle mutation has triggered the
            // invalidation, but keep both changes within this same lock.
            generation.CommandText = "INSERT INTO app_settings (key,value) VALUES ($key,$token);";
            generation.Parameters.AddWithValue("$key", PassiveSettleReceiptKey(thread.ThreadId));
            generation.Parameters.AddWithValue("$token", token);
            if (generation.ExecuteNonQuery() != 1 ||
                snoozeClock is not null && !HasLiveUnpinSnooze(expected, snoozeClock)) return null;
            tx.Commit();
            return new(new SidebarSettleUndoReceipt(thread, expected, unpinned, token, before.Revision, before.Settings, before.SettledOrder, null));
        }
    }

    public ThreadUiState? TryUndoSidebarSettle(SidebarSettleUndoReceipt receipt, DateTimeOffset now)
    {
        if (receipt.Settled.SettledAt is not { } changedAt || now < changedAt || receipt.Previous.SnoozedUntil <= now)
            return null;
        return TryRestoreSidebarLifecycle(receipt);
    }

    public ThreadUiState? TryUndoSidebarUnpin(SidebarUnpinUndoReceipt receipt) =>
        receipt.Unpinned.SnoozedUntil is null ? TryRestoreSidebarLifecycle(receipt.Capability) : null;

    public ThreadUiState? TryUndoSnoozedSidebarUnpin(SidebarUnpinUndoReceipt receipt, TimeProvider? clock = null)
    {
        var snoozeClock = clock ?? TimeProvider.System;
        return HasLiveUnpinSnooze(receipt.Unpinned, snoozeClock)
            ? TryRestoreSidebarLifecycle(receipt.Capability, snoozeClock) : null;
    }

    private static bool HasLiveUnpinSnooze(ThreadUiState state, TimeProvider clock) =>
        state.SnoozedUntil is { } deadline && deadline > clock.GetUtcNow();

    private ThreadUiState? TryRestoreSidebarLifecycle(SidebarSettleUndoReceipt receipt, TimeProvider? snoozeClock = null)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            var current = ObservePassiveSettleRow(connection, tx, receipt.Thread, receipt.Settled);
            if (current is not { } exact || exact.Revision != receipt.Revision ||
                exact.Settings != receipt.ProjectSettings || exact.SettledOrder != receipt.SettledOrder ||
                receipt.Shelf is { } savedShelf &&
                    (ReadPassiveSettleShelf(connection, tx, receipt.Thread.ProjectId) is not { } shelf ||
                     !shelf.SequenceEqual(savedShelf))) return null;
            using var generation = connection.CreateCommand();
            generation.Transaction = tx;
            generation.CommandText = "SELECT value FROM app_settings WHERE key=$key;";
            generation.Parameters.AddWithValue("$key", PassiveSettleReceiptKey(receipt.Thread.ThreadId));
            if (!string.Equals(generation.ExecuteScalar() as string, receipt.Token, StringComparison.Ordinal))
                return null;
            WriteThreadUiState(connection, tx, receipt.Thread.ThreadId, receipt.Previous);
            if (snoozeClock is not null && !HasLiveUnpinSnooze(receipt.Previous, snoozeClock)) return null;
            tx.Commit();
            return receipt.Previous;
        }
    }

    private static (string Revision, string? Settings, string? SettledOrder)? ObservePassiveSettleRow(
        SqliteConnection connection, SqliteTransaction tx, ThreadRecord thread, ThreadUiState state, bool bulk = false)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT t.updated_at, p.value,
                   (SELECT value FROM app_settings WHERE key='sidebar.manualSettledOrder:' || t.project_id),
                   COALESCE(json_extract(t.payload_json,'$.lastActivityAt'), t.updated_at)
            FROM threads t JOIN thread_ui_state u ON u.thread_id=t.thread_id
            LEFT JOIN app_settings p ON p.key='project.settings:' || t.project_id
            WHERE t.thread_id=$id AND t.project_id=$project
              AND json_extract(t.payload_json,'$.status')=$status
              AND json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
              AND json_extract(t.payload_json,'$.importedConversation') IS NULL
              AND u.is_pinned=$pinned AND u.is_settled=$settled AND u.is_archived=0
              AND u.auto_settle=$auto AND u.sort_index IS $rank AND u.snoozed_until IS $snooze
              AND u.branch IS $branch AND u.worktree_path IS NULL AND u.settled_at IS $at
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id=$id)
              AND ($bulk = 0 OR (
                   json_extract(t.payload_json,'$.threadId') = t.thread_id
                   AND json_extract(t.payload_json,'$.projectId') = t.project_id
                   AND json_extract(t.payload_json,'$.forkedFrom') IS NULL
                   AND COALESCE(json_extract(t.payload_json,'$.isBorrowedWorktree'),0)=0
                   AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.parent_id=$id
                       AND COALESCE(json_extract(d.payload_json,'$.State'),-1)
                           NOT IN ($completed,$failed,$cancelled,$interrupted))))
              AND (p.value IS NULL OR (length(p.value)<=65536 AND json_valid(p.value)
                AND COALESCE(json_extract(p.value,'$.remoteHost'),'')=''
                AND COALESCE(json_extract(p.value,'$.workspace'),'')=''
                AND COALESCE(json_extract(p.value,'$.archived'),0)=0
                AND COALESCE(json_extract(p.value,'$.worktreeIdleDays'),0)=0
                AND COALESCE(json_extract(p.value,'$.worktreeSettledDays'),0)=0
                AND COALESCE(json_extract(p.value,'$.cleanupDeletedWorktrees'),0)=0
                AND COALESCE(json_extract(p.value,'$.cleanupIntegratedWorktrees'),0)=0
                AND COALESCE(json_extract(p.value,'$.cleanupUnchangedWorktrees'),0)=0
                AND NOT EXISTS (SELECT 1 FROM json_each(p.value,'$.actions') a
                   WHERE COALESCE(json_extract(a.value,'$.runOnSettle'),0)<>0
                      OR COALESCE(json_extract(a.value,'$.stopOnSettle'),0)<>0)));
            """;
        cmd.Parameters.AddWithValue("$bulk", bulk);
        cmd.Parameters.AddWithValue("$completed", (int)DelegatedTaskState.Completed);
        cmd.Parameters.AddWithValue("$failed", (int)DelegatedTaskState.Failed);
        cmd.Parameters.AddWithValue("$cancelled", (int)DelegatedTaskState.Cancelled);
        cmd.Parameters.AddWithValue("$interrupted", (int)DelegatedTaskState.Interrupted);
        cmd.Parameters.AddWithValue("$id", thread.ThreadId);
        cmd.Parameters.AddWithValue("$project", thread.ProjectId);
        cmd.Parameters.AddWithValue("$status", (int)thread.Status);
        cmd.Parameters.AddWithValue("$pinned", state.IsPinned);
        cmd.Parameters.AddWithValue("$settled", state.IsSettled);
        cmd.Parameters.AddWithValue("$auto", state.AutoSettleEnabled);
        cmd.Parameters.AddWithValue("$rank", (object?)state.SortIndex ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$branch", (object?)state.Branch ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$snooze", (object?)state.SnoozedUntil?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$at", (object?)state.PersistableSettledAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(3) ||
            !DateTimeOffset.TryParse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.None, out var activity) ||
            activity != thread.LastActivityAt) return null;
        var order = reader.IsDBNull(2) ? null : reader.GetString(2);
        if (order?.Length > 65536) return null;
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), order);
    }

    private static (string Id, long? Rank, long Pinned, long Settled, long Archived, string? Snooze)[]? ReadPassiveSettleShelf(
        SqliteConnection connection, SqliteTransaction tx, string projectId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT t.thread_id,u.sort_index,COALESCE(u.is_pinned,t.is_pinned),COALESCE(u.is_settled,t.is_settled),
                   COALESCE(u.is_archived,0),u.snoozed_until
            FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.project_id=$project ORDER BY t.thread_id COLLATE BINARY LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$limit", PassiveSettleShelfCapacity + 1);
        using var reader = cmd.ExecuteReader();
        var rows = new List<(string, long?, long, long, long, string?)>();
        while (reader.Read())
        {
            if (rows.Count == PassiveSettleShelfCapacity) return null;
            rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetInt64(1), reader.GetInt64(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }
        return rows.ToArray();
    }
}
