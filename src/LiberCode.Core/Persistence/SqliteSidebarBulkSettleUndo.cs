using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed class SidebarBulkSettleUndoReceipt
{
    internal SidebarBulkSettleUndoReceipt(SqliteOrchestrationEngine owner, SidebarSettleUndoReceipt[] rows,
        string? groupDocument,
        (string Id, long? Rank, long Pinned, long Settled, long Archived, string? Snooze)[] shelf)
    {
        Owner = owner;
        Rows = rows;
        GroupDocument = groupDocument;
        Shelf = shelf;
        Applied = new System.Collections.ObjectModel.ReadOnlyDictionary<string, ThreadUiState>(
            rows.ToDictionary(row => row.Thread.ThreadId, row => row.Settled, StringComparer.Ordinal));
    }

    private int _used;
    internal SqliteOrchestrationEngine Owner { get; }
    internal SidebarSettleUndoReceipt[] Rows { get; }
    internal string? GroupDocument { get; }
    internal (string Id, long? Rank, long Pinned, long Settled, long Archived, string? Snooze)[] Shelf { get; }
    internal bool Consume() => Interlocked.Exchange(ref _used, 1) == 0;
    public IReadOnlyDictionary<string, ThreadUiState> Applied { get; }
}

public sealed partial class SqliteOrchestrationEngine
{
    public SidebarBulkSettleUndoReceipt? TrySettleSidebarThreadsWithUndo(
        IReadOnlyList<(ThreadRecord Thread, ThreadUiState Expected)> requested, TimeProvider? clock = null)
    {
        if (requested.Count is < 2 or > 8) return null;
        var targets = requested.ToArray();
        if (targets.Length is < 2 or > 8) return null;
        var project = targets[0].Thread.ProjectId;
        var ids = targets.Select(target => target.Thread.ThreadId).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != targets.Length || targets.Any(target => target.Thread.ProjectId != project)) return null;
        clock ??= TimeProvider.System;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            var now = clock.GetUtcNow();
            var groupDocument = ReadBulkSettleSetting(connection, tx, SidebarActiveGroupDocument.Key);
            if (!SidebarActiveGroupDocument.TryRead(groupDocument, out var groups) ||
                groups.Projects.Any(group => group.ProjectId == project && group.Members.Any(member => ids.Contains(member.ThreadId))))
                return null;

            var rows = new List<SidebarSettleUndoReceipt>(targets.Length);
            foreach (var (thread, expected) in targets)
            {
                if (thread.IsSettled || expected.IsSettled || expected.IsArchived || expected.SettledAt is not null || expected.WorktreePath is not null ||
                    thread.IsPinned != expected.IsPinned || expected.IsPinned && expected.SortIndex is null ||
                    !expected.IsPinned && expected.SnoozedUntil is null || expected.SnoozedUntil <= now ||
                    thread is not { ForkedFrom: null, IsBorrowedWorktree: false, LocalSideChatParentId: null, ImportedConversation: null } ||
                    thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                        ThreadStatus.Failed or ThreadStatus.Cancelled) ||
                    ObservePassiveSettleRow(connection, tx, thread, expected, bulk: true) is not { } before)
                    return null;
                var settled = expected with { IsPinned = false, IsSettled = true, SnoozedUntil = null, SettledAt = now };
                rows.Add(new(thread, expected, settled, Guid.NewGuid().ToString("N"), before.Revision,
                    before.Settings, before.SettledOrder, null));
            }

            using var generation = connection.CreateCommand();
            generation.Transaction = tx;
            generation.CommandText = InvalidatePassiveSettleReceiptSchema;
            generation.ExecuteNonQuery();
            generation.CommandText = "INSERT INTO app_settings (key,value) VALUES ($key,$token);";
            var key = generation.Parameters.AddWithValue("$key", "");
            var token = generation.Parameters.AddWithValue("$token", "");
            foreach (var row in rows)
            {
                WriteThreadUiState(connection, tx, row.Thread.ThreadId, row.Settled);
                key.Value = PassiveSettleReceiptKey(row.Thread.ThreadId);
                token.Value = row.Token;
                if (generation.ExecuteNonQuery() != 1) return null;
            }

            if (ReadPassiveSettleShelf(connection, tx, project) is not { } shelf ||
                shelf.Count(row => ids.Contains(row.Id)) != rows.Count)
                return null;

            var receipt = new SidebarBulkSettleUndoReceipt(this, rows.ToArray(), groupDocument, shelf);
            var appliedAt = clock.GetUtcNow();
            if (appliedAt < now || rows.Any(row => row.Previous.SnoozedUntil <= appliedAt)) return null;
            tx.Commit();
            return receipt;
        }
    }

    public IReadOnlyDictionary<string, ThreadUiState> TryUndoSidebarBulkSettle(
        SidebarBulkSettleUndoReceipt receipt, IReadOnlySet<string> eligible, TimeProvider? clock = null)
    {
        var restored = new Dictionary<string, ThreadUiState>(StringComparer.Ordinal);
        if (!ReferenceEquals(this, receipt.Owner) || !receipt.Consume()) return restored;
        clock ??= TimeProvider.System;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            var witness = receipt.Rows[0];
            var project = witness.Thread.ProjectId;
            var ids = receipt.Applied.Keys.ToHashSet(StringComparer.Ordinal);
            if (ReadBulkSettleSetting(connection, tx, SidebarActiveGroupDocument.Key) != receipt.GroupDocument ||
                ReadBulkSettleSetting(connection, tx, "project.settings:" + project) != witness.ProjectSettings ||
                ReadBulkSettleSetting(connection, tx, "sidebar.manualSettledOrder:" + project) != witness.SettledOrder ||
                ReadPassiveSettleShelf(connection, tx, project) is not { } shelf ||
                !shelf.Where(row => !ids.Contains(row.Id)).SequenceEqual(receipt.Shelf.Where(row => !ids.Contains(row.Id))))
                return restored;

            var now = clock.GetUtcNow();
            var winners = receipt.Rows.Where(row =>
                eligible.Contains(row.Thread.ThreadId) && row.Settled.SettledAt is { } changedAt && now >= changedAt &&
                !(row.Previous.SnoozedUntil <= now) &&
                ObservePassiveSettleRow(connection, tx, row.Thread, row.Settled, bulk: true) is { } exact &&
                exact.Revision == row.Revision && exact.Settings == row.ProjectSettings &&
                exact.SettledOrder == row.SettledOrder &&
                ReadBulkSettleSetting(connection, tx, PassiveSettleReceiptKey(row.Thread.ThreadId)) == row.Token &&
                (!row.Previous.IsPinned || !shelf.Any(other => ids.Contains(other.Id) && other.Id != row.Thread.ThreadId &&
                    other.Pinned != 0 && other.Rank == row.Previous.SortIndex))).ToArray();

            foreach (var winner in winners)
            {
                WriteThreadUiState(connection, tx, winner.Thread.ThreadId, winner.Previous);
                restored.Add(winner.Thread.ThreadId, winner.Previous);
            }

            using var retire = connection.CreateCommand();
            retire.Transaction = tx;
            retire.CommandText = "DELETE FROM app_settings WHERE key=$key AND value=$token;";
            var key = retire.Parameters.AddWithValue("$key", "");
            var token = retire.Parameters.AddWithValue("$token", "");
            foreach (var row in receipt.Rows)
            {
                key.Value = PassiveSettleReceiptKey(row.Thread.ThreadId);
                token.Value = row.Token;
                retire.ExecuteNonQuery();
            }

            var completedAt = clock.GetUtcNow();
            if (completedAt < now || winners.Any(row => row.Previous.SnoozedUntil <= completedAt))
                return new Dictionary<string, ThreadUiState>(StringComparer.Ordinal);
            tx.Commit();
            return restored;
        }
    }

    private static string? ReadBulkSettleSetting(SqliteConnection connection, SqliteTransaction tx, string key)
    {
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT value FROM app_settings WHERE key=$key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }
}
