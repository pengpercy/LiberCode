using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

// No conversation bodies or credentials are part of an undo offer.
public sealed record SidebarSnoozeTarget(string ThreadId, string ProjectId, ThreadStatus Status,
    DateTimeOffset? Activity, ThreadUiState? State);

public sealed record SidebarSnoozeUndoResult(IReadOnlyList<SidebarSnoozeTarget> Restored,
    IReadOnlyDictionary<string, DateTimeOffset?> PeerDeadlines);

public sealed class SidebarSnoozeClaim
{
    internal SidebarSnoozeClaim(SidebarSnoozeTarget prior, DateTimeOffset until, string? rawPrior)
    {
        Prior = prior;
        Applied = prior with { State = (prior.State ?? new ThreadUiState(false, false, false, null, true, null, null, null))
            with { SnoozedUntil = until } };
        RawPrior = rawPrior;
    }

    public SidebarSnoozeTarget Prior { get; }
    public SidebarSnoozeTarget Applied { get; }
    internal string? RawPrior { get; }
    internal string Token { get; } = Guid.NewGuid().ToString("N");
}

public sealed partial class SqliteOrchestrationEngine
{
    // A timestamp isn't an identity. A peer can wake a row and schedule it for
    // the very same instant again. Also cover generic and timer writers without
    // changing their behavior. INSERT also covers SQLite REPLACE: implicit
    // deletion may not fire DELETE triggers when recursive triggers are off.
    private const string SidebarSnoozeClaimSchema = """
        CREATE TABLE IF NOT EXISTS sidebar_snooze_claims (
            thread_id TEXT PRIMARY KEY, token TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE TRIGGER IF NOT EXISTS sidebar_snooze_claim_insert AFTER INSERT ON thread_ui_state
        BEGIN
            DELETE FROM sidebar_snooze_claims WHERE thread_id = NEW.thread_id;
        END;
        CREATE TRIGGER IF NOT EXISTS sidebar_snooze_claim_update AFTER UPDATE OF snoozed_until ON thread_ui_state
        WHEN OLD.snoozed_until IS NOT NULL
        BEGIN
            DELETE FROM sidebar_snooze_claims WHERE thread_id = OLD.thread_id;
        END;
        CREATE TRIGGER IF NOT EXISTS sidebar_snooze_claim_delete AFTER DELETE ON thread_ui_state
        WHEN OLD.snoozed_until IS NOT NULL
        BEGIN
            DELETE FROM sidebar_snooze_claims WHERE thread_id = OLD.thread_id;
        END;
        """;

    public IReadOnlyList<SidebarSnoozeClaim> SnoozeSidebarThreads(
        IReadOnlyList<SidebarSnoozeTarget> targets, DateTimeOffset until) =>
        SnoozeSidebarThreads(targets, until, checkPresetPreference: false, expectedPreference: null);

    public SidebarSnoozeClaim? SnoozeSidebarPresetWithUndo(SidebarSnoozeTarget target, DateTimeOffset until,
        string? expectedPreference) => target.State?.SnoozedUntil is null
        ? SnoozeSidebarThreads([target], until, checkPresetPreference: true, expectedPreference).SingleOrDefault()
        : null;

    private IReadOnlyList<SidebarSnoozeClaim> SnoozeSidebarThreads(
        IReadOnlyList<SidebarSnoozeTarget> targets, DateTimeOffset until, bool checkPresetPreference, string? expectedPreference)
    {
        if (until <= DateTimeOffset.UtcNow || targets.Count == 0) return [];
        lock (_sync)
        {
            using var db = OpenConnection();
            db.DefaultTimeout = 1;
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            if (checkPresetPreference)
            {
                cmd.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
                cmd.Parameters.AddWithValue("$key", SidebarSnoozePresets.SettingKey);
                if (!Equals(cmd.ExecuteScalar(), expectedPreference)) return [];
            }
            var changed = new List<SidebarSnoozeClaim>();
            foreach (var target in targets.DistinctBy(t => t.ThreadId))
            {
                if (target.State?.SnoozedUntil == until || !OwnsSnoozeTarget(cmd, target, null, out var prior)) continue;
                var claim = new SidebarSnoozeClaim(target, until, prior);
                cmd.CommandText = target.State is null
                    ? """
                      INSERT INTO thread_ui_state(thread_id, is_pinned, is_settled, is_archived, snoozed_until, auto_settle)
                      VALUES($id, 0, 0, 0, $until, 1);
                      """
                    : "UPDATE thread_ui_state SET snoozed_until = $until WHERE thread_id = $id AND snoozed_until IS $prior;";
                cmd.Parameters.AddWithValue("$until", until.ToString("O", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("$prior", (object?)prior ?? DBNull.Value);
                if (cmd.ExecuteNonQuery() != 1) continue;
                cmd.CommandText = """
                    INSERT INTO sidebar_snooze_claims(thread_id, token) VALUES($id, $newToken)
                    ON CONFLICT(thread_id) DO UPDATE SET token = excluded.token;
                    """;
                cmd.Parameters.AddWithValue("$newToken", claim.Token);
                cmd.ExecuteNonQuery();
                changed.Add(claim);
            }
            if (until <= DateTimeOffset.UtcNow) return [];
            tx.Commit();
            return changed;
        }
    }

    public SidebarSnoozeUndoResult UndoSidebarSnooze(IReadOnlyList<SidebarSnoozeClaim> claims) =>
        UndoSidebarSnooze(claims, TimeProvider.System);

    internal SidebarSnoozeUndoResult UndoSidebarSnooze(IReadOnlyList<SidebarSnoozeClaim> claims, TimeProvider clock)
    {
        var peerDeadlines = new Dictionary<string, DateTimeOffset?>(StringComparer.Ordinal);
        if (claims.Count == 0) return new([], peerDeadlines);
        lock (_sync)
        {
            using var db = OpenConnection();
            db.DefaultTimeout = 1;
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            var restored = new List<SidebarSnoozeTarget>();
            foreach (var claim in claims.DistinctBy(c => c.Applied.ThreadId))
            {
                if (!OwnsSnoozeTarget(cmd, claim.Applied, claim.Token, out var deadline, peerDeadlines)) continue;
                var now = clock.GetUtcNow();
                if (!(claim.Applied.State?.SnoozedUntil > now)) continue;
                var target = claim.Prior;
                if (target.State is { SnoozedUntil: { } wake } state && wake <= now)
                    target = target with { State = state with { SnoozedUntil = null } };
                // Only delete a row we inserted ourselves, still exactly at our
                // defaults. Never overwrite another UI preference to undo a wake.
                cmd.CommandText = target.State is null
                    ? "DELETE FROM thread_ui_state WHERE thread_id = $id AND snoozed_until = $deadline;"
                    : "UPDATE thread_ui_state SET snoozed_until = $prior WHERE thread_id = $id AND snoozed_until = $deadline;";
                cmd.Parameters.AddWithValue("$deadline", deadline!);
                cmd.Parameters.AddWithValue("$prior", target.State?.SnoozedUntil is null ? DBNull.Value : claim.RawPrior!);
                if (cmd.ExecuteNonQuery() == 1) restored.Add(target);
            }
            tx.Commit();
            return new(restored, peerDeadlines);
        }
    }

    // Read under the same immediate transaction as the write. Missing UI state
    // is distinct from an existing row with defaults. Never infer a prior wake
    // from the in-memory picker alone. Preserve the exact stored representation.
    private static bool OwnsSnoozeTarget(SqliteCommand cmd, SidebarSnoozeTarget target, string? token,
        out string? raw, Dictionary<string, DateTimeOffset?>? peerDeadlines = null, bool allowWaitingQuestion = false)
    {
        raw = null;
        if (target.State is { IsArchived: true } or { IsPinned: true } or { IsSettled: true } or { SettledAt: not null } ||
            (allowWaitingQuestion
                ? target.Status is not (ThreadStatus.Running or ThreadStatus.Waiting)
                : target.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                    ThreadStatus.Failed or ThreadStatus.Cancelled))) return false;
        cmd.CommandText = """
            SELECT COALESCE(json_extract(t.payload_json,'$.lastActivityAt'),t.updated_at),
                   u.thread_id, u.snoozed_until, u.auto_settle, u.sort_index, u.branch, u.worktree_path,
                   EXISTS (SELECT 1 FROM sidebar_snooze_claims WHERE thread_id=$id AND token=$token)
              FROM threads t
              LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
              LEFT JOIN app_settings p ON p.key='project.settings:' || t.project_id
             WHERE t.thread_id=$id AND t.project_id=$project
               AND COALESCE(u.is_pinned,t.is_pinned)=0 AND COALESCE(u.is_settled,t.is_settled)=0
               AND COALESCE(u.is_archived,0)=0 AND u.settled_at IS NULL AND u.archived_at IS NULL
               AND json_extract(t.payload_json,'$.threadId')=$id AND json_extract(t.payload_json,'$.projectId')=$project
               AND json_extract(t.payload_json,'$.status')=$status
               AND json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
               AND json_extract(t.payload_json,'$.importedConversation') IS NULL
               AND (p.value IS NULL OR (COALESCE(json_extract(p.value,'$.archived'),0)=0
                   AND COALESCE(json_extract(p.value,'$.remoteHost'),'')=''))
               AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id=$id)
               AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.parent_id=$id AND
                   COALESCE(json_extract(d.payload_json,'$.State'),-1) NOT IN ($done,$failed,$cancelled,$interrupted));
            """;
        cmd.Parameters.Clear();
        cmd.Parameters.AddWithValue("$id", target.ThreadId);
        cmd.Parameters.AddWithValue("$project", target.ProjectId);
        cmd.Parameters.AddWithValue("$status", (int)target.Status);
        cmd.Parameters.AddWithValue("$token", (object?)token ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$done", (int)DelegatedTaskState.Completed);
        cmd.Parameters.AddWithValue("$failed", (int)DelegatedTaskState.Failed);
        cmd.Parameters.AddWithValue("$cancelled", (int)DelegatedTaskState.Cancelled);
        cmd.Parameters.AddWithValue("$interrupted", (int)DelegatedTaskState.Interrupted);
        using var row = cmd.ExecuteReader();
        if (!row.Read() || row.GetValue(0) is not string stamp ||
            !DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var activity) ||
            activity != target.Activity) return false;
        DateTimeOffset? wake = null;
        if (!row.IsDBNull(2))
        {
            raw = row.GetString(2);
            if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var actual)) return false;
            wake = actual;
        }
        // A rejected Undo must not leave the old deadline visible. Return
        // just the authoritative wake, never a peer's unrelated UI settings.
        if (peerDeadlines is not null && target.State?.SnoozedUntil != wake)
            peerDeadlines[target.ThreadId] = wake;
        if (token is not null && !row.GetBoolean(7)) return false;
        if (row.IsDBNull(1)) return target.State is null;
        return target.State is { } state && row.GetBoolean(3) == state.AutoSettleEnabled &&
            (row.IsDBNull(4) ? (long?)null : row.GetInt64(4)) == state.SortIndex &&
            (row.IsDBNull(5) ? null : row.GetString(5)) == state.Branch &&
            (row.IsDBNull(6) ? null : row.GetString(6)) == state.WorktreePath &&
            (wake is null ? state.SnoozedUntil is null : state.SnoozedUntil is { } expected && wake.Value.EqualsExact(expected));
    }
}
