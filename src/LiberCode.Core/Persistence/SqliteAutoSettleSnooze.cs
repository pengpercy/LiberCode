using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public enum AutoSettleSnoozeObservationKind { Unsupported, Tracked, Denied }

/// <summary>Opaque witness for the exact pending snooze observed by the displayed owner.</summary>
public sealed class AutoSettleSnoozeWitness
{
    internal AutoSettleSnoozeWitness(string threadId, string epoch, string generation, string deadline, string policy)
    {
        ThreadId = threadId;
        Epoch = epoch;
        Generation = generation;
        Deadline = deadline;
        Policy = policy;
    }
    internal string ThreadId { get; }
    internal string Epoch { get; }
    internal string Generation { get; }
    internal string Deadline { get; }
    internal string Policy { get; }

    /// <summary>Compare opaque observed generations without exposing their
    /// authorization data. A changed policy or epoch cannot be bridged by
    /// a stale presentation claim.</summary>
    public bool IsReplacementInSameAuthorization(AutoSettleSnoozeWitness? prior) =>
        prior is not null &&
        string.Equals(ThreadId, prior.ThreadId, StringComparison.Ordinal) &&
        string.Equals(Epoch, prior.Epoch, StringComparison.Ordinal) &&
        string.Equals(Policy, prior.Policy, StringComparison.Ordinal) &&
        !string.Equals(Generation, prior.Generation, StringComparison.Ordinal) &&
        !string.Equals(Deadline, prior.Deadline, StringComparison.Ordinal);
}

public sealed record AutoSettleSnoozeObservation(AutoSettleSnoozeObservationKind Kind,
    ThreadUiState? State = null, AutoSettleSnoozeWitness? Witness = null, bool AllowsLegacyWake = false);

public sealed partial class SqliteOrchestrationEngine
{
    private const string AutoSettleSnoozeCaptureKey = "desktop.sidebar.auto-settle-snooze-capture.v2";
    private const string AutoSettleSnoozeTable = "auto_settle_snooze_observation_v2";
    private const int SnoozePending = 0, SnoozeWoken = 1, SnoozeExcluded = 2;
    private const string SnoozeEpochSql = "(SELECT value FROM app_settings WHERE key='desktop.sidebar.auto-settle-snooze-capture.v2')";
    private const string CapturingSnoozesSql = """
        EXISTS(SELECT 1 FROM app_settings v2 JOIN app_settings v1 ON v1.key='desktop.sidebar.auto-settle-capture.v1'
          JOIN app_settings p ON p.key='desktop.sidebar.auto-settle-policy.v1'
          WHERE v2.key='desktop.sidebar.auto-settle-snooze-capture.v2'
            AND typeof(v2.value)='text' AND length(v2.value)=100 AND length(v1.value)=33
            AND substr(v2.value,1,33)=v1.value AND substr(v2.value,34,1)='|' AND substr(v2.value,68,1)='|'
            AND substr(v2.value,69,32) NOT GLOB '*[^0-9a-f]*' AND substr(v2.value,69,32)<>'00000000000000000000000000000000'
            AND CASE WHEN json_valid(p.value) THEN
              json_type(p.value,'$.days')='integer' AND json_extract(p.value,'$.days') BETWEEN 1 AND 90
              AND json_extract(p.value,'$.enrolledAtUtc')=substr(v2.value,35,33)
              AND json_type(p.value,'$.revision')='text' AND length(json_extract(p.value,'$.revision'))=32
              AND json_extract(p.value,'$.revision') NOT GLOB '*[^0-9a-f]*'
              AND json_extract(p.value,'$.revision')<>'00000000000000000000000000000000'
              AND p.value='{"days":'||json_extract(p.value,'$.days')||',"enrolledAtUtc":"'||substr(v2.value,35,33)
                ||'","revision":"'||json_extract(p.value,'$.revision')||'"}'
              ELSE 0 END)
        """;
    private const string PristineNew = """
        NEW.is_pinned=0 AND NEW.is_settled=0 AND NEW.is_archived=0 AND NEW.auto_settle=1
        AND NEW.worktree_path IS NULL AND NEW.settled_at IS NULL AND NEW.archived_at IS NULL
        """;
    private const string PristineOld = """
        OLD.is_pinned=0 AND OLD.is_settled=0 AND OLD.is_archived=0 AND OLD.auto_settle=1
        AND OLD.worktree_path IS NULL AND OLD.settled_at IS NULL AND OLD.archived_at IS NULL
        """;
    private const string NewDeadline = "typeof(NEW.snoozed_until)='text' AND length(CAST(NEW.snoozed_until AS BLOB))=33";
    // Keep classification and generation in the same UPDATE. A generic clear
    // always becomes Excluded; only the two trusted, transaction-local callers
    // may promote that exact changed row. One receipt per thread, not history.
    private static readonly string ContinueSnoozeSql = $"""
        epoch={SnoozeEpochSql} AND OLD.thread_id=NEW.thread_id
        AND ({PristineOld}) AND ({PristineNew}) AND ({NewDeadline})
        AND ((state=0 AND pending_deadline IS OLD.snoozed_until) OR (state=1 AND OLD.snoozed_until IS NULL))
        """;
    private static readonly string StartSnoozeSql = $"""
        OLD.thread_id=NEW.thread_id AND ({PristineOld}) AND ({PristineNew})
        AND OLD.snoozed_until IS NULL AND ({NewDeadline})
        """;

    private static readonly (string Type, string Name, string Sql)[] AutoSettleSnoozeSchema =
    [
        ("table", AutoSettleSnoozeTable, """
            CREATE TABLE auto_settle_snooze_observation_v2 (
                thread_id TEXT PRIMARY KEY REFERENCES threads(thread_id) ON DELETE CASCADE,
                epoch TEXT NOT NULL, state INTEGER NOT NULL CHECK(state IN (0,1,2)),
                generation TEXT NOT NULL CHECK(length(generation)=32),
                pending_deadline TEXT, last_wake_utc TEXT,
                CHECK((state=0 AND pending_deadline IS NOT NULL) OR
                      (state=1 AND pending_deadline IS NULL AND last_wake_utc IS NOT NULL) OR
                      (state=2 AND pending_deadline IS NULL AND last_wake_utc IS NULL))
            ) WITHOUT ROWID
            """),
        ("trigger", "auto_settle_snooze_insert_v2", $"""
            CREATE TRIGGER auto_settle_snooze_insert_v2 AFTER INSERT ON thread_ui_state
            WHEN (({CapturingSnoozesSql}) OR EXISTS(SELECT 1 FROM auto_settle_snooze_observation_v2 WHERE thread_id=NEW.thread_id))
              AND EXISTS(SELECT 1 FROM threads WHERE thread_id=NEW.thread_id)
            BEGIN
                UPDATE auto_settle_snooze_observation_v2 SET state=2,pending_deadline=NULL,last_wake_utc=NULL
                WHERE thread_id=NEW.thread_id AND NOT ({CapturingSnoozesSql});
                INSERT INTO auto_settle_snooze_observation_v2(thread_id,epoch,state,generation,pending_deadline,last_wake_utc)
                SELECT NEW.thread_id,{SnoozeEpochSql},CASE WHEN ({PristineNew}) AND ({NewDeadline}) THEN 0 ELSE 2 END,
                  lower(hex(randomblob(16))),CASE WHEN ({PristineNew}) AND ({NewDeadline}) THEN NEW.snoozed_until END,NULL
                WHERE ({CapturingSnoozesSql}) AND (NOT ({PristineNew}) OR NEW.snoozed_until IS NOT NULL
                    OR EXISTS(SELECT 1 FROM auto_settle_snooze_observation_v2 WHERE thread_id=NEW.thread_id))
                ON CONFLICT(thread_id) DO UPDATE SET epoch=excluded.epoch,state=2,
                  generation=excluded.generation,pending_deadline=NULL,last_wake_utc=NULL;
            END
            """),
        ("trigger", "auto_settle_snooze_update_v2", $"""
            CREATE TRIGGER auto_settle_snooze_update_v2 AFTER UPDATE ON thread_ui_state
            WHEN (({CapturingSnoozesSql}) OR EXISTS(SELECT 1 FROM auto_settle_snooze_observation_v2 WHERE thread_id IN (OLD.thread_id,NEW.thread_id)))
              AND (OLD.thread_id IS NOT NEW.thread_id
              OR OLD.is_pinned IS NOT NEW.is_pinned OR OLD.is_settled IS NOT NEW.is_settled OR OLD.is_archived IS NOT NEW.is_archived
              OR OLD.snoozed_until IS NOT NEW.snoozed_until OR OLD.auto_settle IS NOT NEW.auto_settle
              OR OLD.worktree_path IS NOT NEW.worktree_path OR OLD.settled_at IS NOT NEW.settled_at
              OR OLD.archived_at IS NOT NEW.archived_at)
            BEGIN
                UPDATE auto_settle_snooze_observation_v2 SET state=2,pending_deadline=NULL,last_wake_utc=NULL
                WHERE thread_id IN (OLD.thread_id,NEW.thread_id) AND NOT ({CapturingSnoozesSql});
                UPDATE auto_settle_snooze_observation_v2 SET epoch={SnoozeEpochSql},
                    state=CASE WHEN ({ContinueSnoozeSql}) THEN 0 ELSE 2 END,
                    generation=CASE WHEN ({ContinueSnoozeSql}) THEN lower(hex(randomblob(16))) ELSE generation END,
                    pending_deadline=CASE WHEN ({ContinueSnoozeSql}) THEN NEW.snoozed_until END,
                    last_wake_utc=CASE WHEN ({ContinueSnoozeSql}) THEN last_wake_utc END
                WHERE ({CapturingSnoozesSql}) AND thread_id=NEW.thread_id AND EXISTS(SELECT 1 FROM threads WHERE thread_id=NEW.thread_id);
                INSERT INTO auto_settle_snooze_observation_v2(thread_id,epoch,state,generation,pending_deadline,last_wake_utc)
                SELECT NEW.thread_id,{SnoozeEpochSql},CASE WHEN ({StartSnoozeSql}) THEN 0 ELSE 2 END,
                    lower(hex(randomblob(16))),CASE WHEN ({StartSnoozeSql}) THEN NEW.snoozed_until END,NULL
                WHERE ({CapturingSnoozesSql}) AND EXISTS(SELECT 1 FROM threads WHERE thread_id=NEW.thread_id)
                    AND NOT EXISTS(SELECT 1 FROM auto_settle_snooze_observation_v2 WHERE thread_id=NEW.thread_id);
                INSERT INTO auto_settle_snooze_observation_v2(thread_id,epoch,state,generation,pending_deadline,last_wake_utc)
                SELECT OLD.thread_id,{SnoozeEpochSql},2,lower(hex(randomblob(16))),NULL,NULL
                WHERE ({CapturingSnoozesSql}) AND OLD.thread_id IS NOT NEW.thread_id AND EXISTS(SELECT 1 FROM threads WHERE thread_id=OLD.thread_id)
                ON CONFLICT(thread_id) DO UPDATE SET epoch=excluded.epoch,state=2,generation=excluded.generation,pending_deadline=NULL,last_wake_utc=NULL;
            END
            """),
        ("trigger", "auto_settle_snooze_delete_v2", $"""
            CREATE TRIGGER auto_settle_snooze_delete_v2 AFTER DELETE ON thread_ui_state
            WHEN (({CapturingSnoozesSql}) OR EXISTS(SELECT 1 FROM auto_settle_snooze_observation_v2 WHERE thread_id=OLD.thread_id))
                AND EXISTS(SELECT 1 FROM threads WHERE thread_id=OLD.thread_id)
            BEGIN
                UPDATE auto_settle_snooze_observation_v2 SET state=2,pending_deadline=NULL,last_wake_utc=NULL
                WHERE thread_id=OLD.thread_id AND NOT ({CapturingSnoozesSql});
                INSERT INTO auto_settle_snooze_observation_v2(thread_id,epoch,state,generation,pending_deadline,last_wake_utc)
                SELECT OLD.thread_id,{SnoozeEpochSql},2,lower(hex(randomblob(16))),NULL,NULL
                WHERE ({CapturingSnoozesSql})
                ON CONFLICT(thread_id) DO UPDATE SET epoch=excluded.epoch,state=2,generation=excluded.generation,pending_deadline=NULL,last_wake_utc=NULL;
            END
            """),
        ("trigger", "auto_settle_snooze_thread_delete_v2", """
            CREATE TRIGGER auto_settle_snooze_thread_delete_v2 AFTER DELETE ON threads
            BEGIN
                DELETE FROM auto_settle_snooze_observation_v2 WHERE thread_id=OLD.thread_id;
            END
            """)
    ];

    private static bool ObserveAutoSettleSnoozeSchema(SqliteConnection connection, SqliteTransaction tx, bool install)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        var present = 0;
        foreach (var (type, name, sql) in AutoSettleSnoozeSchema)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "SELECT sql FROM sqlite_schema WHERE type=$type AND name=$name;";
            cmd.Parameters.AddWithValue("$type", type);
            cmd.Parameters.AddWithValue("$name", name);
            var value = cmd.ExecuteScalar();
            if (value is null) continue;
            if (value is not string actual || actual != sql) return false;
            present++;
        }
        if (present == AutoSettleSnoozeSchema.Length) return true;
        if (!install || present != 0) return false;
        cmd.Parameters.Clear();
        foreach (var (_, _, sql) in AutoSettleSnoozeSchema)
        {
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        return ObserveAutoSettleSnoozeSchema(connection, tx, install: false);
    }

    private static bool EnableAutoSettleSnoozeObservation(SqliteConnection connection, SqliteTransaction tx,
        DateTimeOffset capture, AutoSettlePolicy next)
    {
        if (!next.Enabled || next.EnrolledAtUtc is not { } enrollment || capture < enrollment ||
            !ObserveAutoSettleSnoozeSchema(connection, tx, install: true)) return false;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO app_settings(key,value) VALUES($key,$value)
            ON CONFLICT(key) DO UPDATE SET value=excluded.value;
            """;
        cmd.Parameters.AddWithValue("$key", AutoSettleSnoozeCaptureKey);
        cmd.Parameters.AddWithValue("$value", FormattableString.Invariant($"{capture:O}|{enrollment:O}|{Guid.NewGuid():N}"));
        return cmd.ExecuteNonQuery() == 1;
    }

    private static void DisableAutoSettleSnoozeObservation(SqliteConnection connection, SqliteTransaction tx)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM app_settings WHERE key=$key;";
        cmd.Parameters.AddWithValue("$key", AutoSettleSnoozeCaptureKey);
        cmd.ExecuteNonQuery();
    }

    private static bool TryReadAutoSettleSnoozeEpoch(SqliteConnection connection, SqliteTransaction tx,
        DateTimeOffset capture, AutoSettlePolicy policy, out string epoch)
    {
        epoch = "";
        if (!policy.Enabled || policy.EnrolledAtUtc is not { } enrollment || capture < enrollment ||
            !TryReadAutoSettleSetting(connection, tx, AutoSettleSnoozeCaptureKey, 128, out var raw) ||
            raw is null || raw.Split('|') is not [var storedCapture, var storedEnrollment, var generation] ||
            storedCapture != capture.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ||
            storedEnrollment != enrollment.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ||
            !IsSnoozeGeneration(generation) || !ObserveAutoSettleSnoozeSchema(connection, tx, install: false)) return false;
        epoch = raw;
        return true;
    }

    private static bool IsSnoozeGeneration(string value) => Guid.TryParseExact(value, "N", out var parsed) &&
        parsed != Guid.Empty && value == parsed.ToString("N");

    private static bool TryReadCurrentAutoSettleSnoozeEpoch(SqliteConnection connection, SqliteTransaction tx,
        out string rawPolicy, out DateTimeOffset capture, out string epoch)
    {
        rawPolicy = epoch = "";
        capture = default;
        if (!TryReadAutoSettleSetting(connection, tx, AutoSettlePolicy.SettingKey, 256, out var raw) || raw is null ||
            !AutoSettlePolicy.TryRead(raw, out var policy) || !policy.Enabled ||
            !ObserveAutoSettleGuards(connection, tx, createIfAllMissing: false) ||
            !TryReadAutoSettleCapture(connection, tx, out capture) ||
            !TryReadAutoSettleSnoozeEpoch(connection, tx, capture, policy, out epoch)) return false;
        rawPolicy = raw;
        return true;
    }

    private sealed record AutoSettleSnoozeReceipt(string ThreadId, string Epoch, string Generation,
        string DeadlineRaw, DateTimeOffset? PriorWake, DateTimeOffset Capture, string PolicyRaw)
    {
        public AutoSettleSnoozeWitness Witness => new(ThreadId, Epoch, Generation, DeadlineRaw, PolicyRaw);
        public bool Matches(AutoSettleSnoozeWitness witness) => witness.ThreadId == ThreadId && witness.Epoch == Epoch &&
            witness.Generation == Generation && witness.Deadline == DeadlineRaw && witness.Policy == PolicyRaw;
    }

    private sealed record SnoozeObservationRow(string Epoch, int State, string Generation, string? Deadline, DateTimeOffset? Wake);

    private static SnoozeObservationRow? ReadAutoSettleSnoozeRow(SqliteConnection connection, SqliteTransaction tx, string id)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT epoch,state,generation,pending_deadline,last_wake_utc FROM auto_settle_snooze_observation_v2
            WHERE thread_id=$id AND typeof(epoch)='text' AND length(CAST(epoch AS BLOB))<=128
              AND typeof(state)='integer' AND typeof(generation)='text' AND length(generation)=32
              AND (pending_deadline IS NULL OR (typeof(pending_deadline)='text' AND length(CAST(pending_deadline AS BLOB))=33))
              AND (last_wake_utc IS NULL OR (typeof(last_wake_utc)='text' AND length(CAST(last_wake_utc AS BLOB))=33));
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return null;
        var state = row.GetInt64(1);
        var generation = row.GetString(2);
        var deadline = row.IsDBNull(3) ? null : row.GetString(3);
        DateTimeOffset? wake = null;
        if (!row.IsDBNull(4))
        {
            var raw = row.GetString(4);
            if (!TryReadAutoSettleEventTime(raw, out var parsed) || raw != parsed.ToString("O", CultureInfo.InvariantCulture)) return null;
            wake = parsed;
        }
        if (!IsSnoozeGeneration(generation) || state is < SnoozePending or > SnoozeExcluded ||
            (state == SnoozePending && (deadline is null || !TryParseSnoozeDeadline(deadline, out _))) ||
            (state == SnoozeWoken && (deadline is not null || wake is null)) ||
            (state == SnoozeExcluded && (deadline is not null || wake is not null))) return null;
        return new(row.GetString(0), (int)state, generation, deadline, wake);
    }

    private static bool TryParseSnoozeDeadline(string raw, out DateTimeOffset deadline) =>
        DateTimeOffset.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out deadline) &&
        raw == deadline.ToString("O", CultureInfo.InvariantCulture);

    private static bool HasObservedAutoSettleSnoozeOwner(SqliteConnection connection, SqliteTransaction tx,
        ThreadRecord thread, DateTimeOffset capture)
    {
        if (!IsAutoSettleOrdinaryRoot(thread) || thread.LastActivityAt is null ||
            !TryReadAutoSettleSetting(connection, tx, "project.location:" + thread.ProjectId, 8192, out var location) ||
            string.IsNullOrWhiteSpace(location) || !Path.IsPathFullyQualified(location) || location.Any(char.IsControl) ||
            !TryReadAutoSettleSetting(connection, tx, "guest.local-project:" + thread.ProjectId, 65536, out var guest) || guest is not null ||
            !TryReadAutoSettleSetting(connection, tx, "project.promoted-from:" + thread.ProjectId, 65536, out var promoted) || promoted is not null ||
            !TryReadAutoSettleSetting(connection, tx, ProjectConfiguration.SettingKey(thread.ProjectId), 65536, out var config) ||
            !IsAutoSettleSafeProjectPolicy(config) ||
            !TryReadAutoSettleSetting(connection, tx, ProjectConfiguration.GlobalActionsKey, 65536, out var global) ||
            !IsAutoSettleSafeProjectPolicy(global)) return false;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT occurred_at,CASE WHEN json_valid(payload_json) THEN json_extract(payload_json,'$.threadId') END,
              CASE WHEN json_valid(payload_json) THEN json_extract(payload_json,'$.projectId') END
            FROM events WHERE thread_id=$id AND event_type='thread.created'
              AND NOT EXISTS(SELECT 1 FROM usage_limit_recovery WHERE thread_id=$id)
              AND NOT EXISTS(SELECT 1 FROM provider_start_receipts WHERE thread_id=$id)
              AND NOT EXISTS(SELECT 1 FROM delegated_tasks WHERE child_id=$id OR parent_id=$id)
              AND NOT EXISTS(SELECT 1 FROM pending_thread_schedule_delete WHERE thread_id=$id)
              AND NOT EXISTS(SELECT 1 FROM local_issue_thread_links WHERE thread_id=$id)
              AND NOT EXISTS(SELECT 1 FROM managed_worktrees WHERE project_id=$project)
              AND NOT EXISTS(SELECT 1 FROM events e WHERE e.thread_id=$id AND e.event_type IN ('thread.reopened_locally',$settled))
            ORDER BY sequence LIMIT 2;
            """;
        cmd.Parameters.AddWithValue("$id", thread.ThreadId);
        cmd.Parameters.AddWithValue("$project", thread.ProjectId);
        cmd.Parameters.AddWithValue("$settled", AutoSettledEvent);
        using var row = cmd.ExecuteReader();
        return row.Read() && TryReadAutoSettleEventTime(row.GetString(0), out var created) && created >= capture &&
            !row.IsDBNull(1) && row.GetString(1) == thread.ThreadId && !row.IsDBNull(2) && row.GetString(2) == thread.ProjectId && !row.Read();
    }

    private static bool TryReadSnoozeOwner(SqliteConnection connection, SqliteTransaction tx, string id,
        ThreadRecord? expected, out ThreadRecord? thread, out ThreadUiState? state, out string? deadlineRaw)
    {
        thread = null;
        state = null;
        deadlineRaw = null;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT t.payload_json,u.thread_id,u.is_pinned,u.is_settled,u.is_archived,u.snoozed_until,u.auto_settle,
              u.sort_index,u.branch,u.worktree_path,u.settled_at,u.archived_at,t.project_id
            FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.thread_id=$id AND typeof(t.is_pinned)='integer' AND t.is_pinned=0 AND typeof(t.is_settled)='integer' AND t.is_settled=0
              AND typeof(t.payload_json)='text' AND length(CAST(t.payload_json AS BLOB))<=4194304
              AND (u.thread_id IS NULL OR (typeof(u.is_pinned)='integer' AND u.is_pinned=0
                AND typeof(u.is_settled)='integer' AND u.is_settled=0 AND typeof(u.is_archived)='integer' AND u.is_archived=0
                AND typeof(u.auto_settle)='integer' AND u.auto_settle=1 AND u.worktree_path IS NULL
                AND u.settled_at IS NULL AND u.archived_at IS NULL
                AND typeof(u.sort_index) IN ('null','integer') AND typeof(u.branch) IN ('null','text')));
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var row = cmd.ExecuteReader();
        if (!row.Read() || row.IsDBNull(0)) return false;
        var raw = row.GetString(0);
        try
        {
            var source = expected ?? JsonSerializer.Deserialize(raw, LiberCodeJsonContext.Default.ThreadRecord);
            if (source is null || DecodeAutoSettleThread(raw, source, exactActivity: false) is not { } current ||
                current.ThreadId != id || current.ProjectId != row.GetString(12)) return false;
            thread = current;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return false; }
        if (row.IsDBNull(1)) return true;
        var rank = row.IsDBNull(7) ? (long?)null : row.GetInt64(7);
        if (rank is < int.MinValue or > int.MaxValue) return false;
        DateTimeOffset? deadline = null;
        if (!row.IsDBNull(5))
        {
            deadlineRaw = row.GetString(5);
            if (!TryParseSnoozeDeadline(deadlineRaw, out var parsed)) return false;
            deadline = parsed;
        }
        state = new(false, false, false, deadline, true, (int?)rank, row.IsDBNull(8) ? null : row.GetString(8), null);
        return true;
    }

    private static bool SameSnoozeState(ThreadUiState? left, ThreadUiState? right) => left == right &&
        (left?.SnoozedUntil is not { } deadline || right?.SnoozedUntil is { } expected && deadline.EqualsExact(expected));

    private static ThreadUiState? RefreshableSnoozeState(ThreadUiState? current, ThreadUiState expected) =>
        current is not null && (expected with { SnoozedUntil = current.SnoozedUntil }) == current ? current : null;

    // Explicit legacy wake can clear a nonordinary owner without authorizing a
    // future inactivity settlement. It still compares the exact durable owner
    // identity and whole UI state, and updates only the snooze column. A live
    // view's running transcript need not equal the last persisted turn.
    private static bool TryReadLegacySnoozeState(SqliteConnection connection, SqliteTransaction tx,
        ThreadRecord expected, out ThreadUiState? state, out string? rawDeadline)
    {
        state = null;
        rawDeadline = null;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT u.is_pinned,u.is_settled,u.is_archived,u.snoozed_until,u.auto_settle,u.sort_index,
              u.branch,u.worktree_path,u.settled_at
            FROM threads t JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.thread_id=$id AND t.project_id=$project AND CASE WHEN json_valid(t.payload_json) THEN
              json_extract(t.payload_json,'$.threadId')=$id AND json_extract(t.payload_json,'$.projectId')=$project
              ELSE 0 END
              AND typeof(u.is_pinned)='integer' AND u.is_pinned IN (0,1)
              AND typeof(u.is_settled)='integer' AND u.is_settled IN (0,1)
              AND typeof(u.is_archived)='integer' AND u.is_archived IN (0,1)
              AND typeof(u.auto_settle)='integer' AND u.auto_settle IN (0,1)
              AND (u.snoozed_until IS NULL OR (typeof(u.snoozed_until)='text' AND length(CAST(u.snoozed_until AS BLOB))<=64))
              AND typeof(u.sort_index) IN ('null','integer') AND typeof(u.branch) IN ('null','text')
              AND typeof(u.worktree_path) IN ('null','text') AND typeof(u.settled_at) IN ('null','text');
            """;
        cmd.Parameters.AddWithValue("$id", expected.ThreadId);
        cmd.Parameters.AddWithValue("$project", expected.ProjectId);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return false;
        // Observe a peer's completed wake as the exact same durable owner.
        // The wake writer still requires a non-null old deadline; this nullable
        // observation can only refresh stale UI, not grant another mutation.
        DateTimeOffset? deadline = null;
        if (!row.IsDBNull(3))
        {
            rawDeadline = row.GetString(3);
            if (!DateTimeOffset.TryParse(rawDeadline, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            deadline = parsed;
        }
        var rank = row.IsDBNull(5) ? (long?)null : row.GetInt64(5);
        if (rank is < int.MinValue or > int.MaxValue) return false;
        DateTimeOffset? settledAt = null;
        if (!row.IsDBNull(8))
        {
            if (!DateTimeOffset.TryParse(row.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp)) return false;
            settledAt = stamp;
        }
        state = new ThreadUiState(row.GetBoolean(0), row.GetBoolean(1), row.GetBoolean(2), deadline,
            row.GetBoolean(4), (int?)rank, row.IsDBNull(6) ? null : row.GetString(6), row.IsDBNull(7) ? null : row.GetString(7))
        { SettledAt = settledAt };
        return true;
    }

    private static AutoSettleSnoozeReceipt? ReadAutoSettlePendingSnooze(SqliteConnection connection, SqliteTransaction tx,
        string id, string rawDeadline)
    {
        if (!TryParseSnoozeDeadline(rawDeadline, out var deadline) ||
            !TryReadCurrentAutoSettleSnoozeEpoch(connection, tx, out var policy, out var capture, out var epoch) || deadline < capture ||
            !TryReadSnoozeOwner(connection, tx, id, expected: null, out var thread, out _, out var currentDeadline) ||
            thread is null || currentDeadline != rawDeadline || !HasObservedAutoSettleSnoozeOwner(connection, tx, thread, capture) ||
            ReadAutoSettleSnoozeRow(connection, tx, id) is not { State: SnoozePending } receipt || receipt.Epoch != epoch ||
            receipt.Deadline != rawDeadline || receipt.Wake < capture) return null;
        return new(id, epoch, receipt.Generation, rawDeadline, receipt.Wake, capture, policy);
    }

    private static bool TryRecordAutoSettleSnoozeWake(SqliteConnection connection, SqliteTransaction tx,
        AutoSettleSnoozeReceipt prior, DateTimeOffset wake)
    {
        if (!TryParseSnoozeDeadline(prior.DeadlineRaw, out var deadline) || wake < prior.Capture || wake > deadline ||
            !TryReadCurrentAutoSettleSnoozeEpoch(connection, tx, out var policy, out var capture, out var epoch) ||
            capture != prior.Capture || epoch != prior.Epoch || policy != prior.PolicyRaw ||
            !TryReadSnoozeOwner(connection, tx, prior.ThreadId, expected: null, out var thread, out var state, out var rawDeadline) ||
            thread is null || state is null || rawDeadline is not null || !HasObservedAutoSettleSnoozeOwner(connection, tx, thread, capture) ||
            ReadAutoSettleSnoozeRow(connection, tx, prior.ThreadId) is not { State: SnoozeExcluded } changed ||
            changed.Epoch != epoch || changed.Generation != prior.Generation) return false;
        var anchor = prior.PriorWake is { } old && old > wake ? old : wake;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE auto_settle_snooze_observation_v2 SET state=1,last_wake_utc=$wake
            WHERE thread_id=$id AND epoch=$epoch AND generation=$generation AND state=2 AND pending_deadline IS NULL AND last_wake_utc IS NULL;
            """;
        cmd.Parameters.AddWithValue("$id", prior.ThreadId);
        cmd.Parameters.AddWithValue("$epoch", epoch);
        cmd.Parameters.AddWithValue("$generation", prior.Generation);
        cmd.Parameters.AddWithValue("$wake", anchor.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        return cmd.ExecuteNonQuery() == 1;
    }

    private static bool TryReadAutoSettleSnoozeWake(SqliteConnection connection, SqliteTransaction tx,
        string ownerId, DateTimeOffset capture, AutoSettlePolicy policy, out DateTimeOffset wake)
    {
        wake = default;
        if (!TryReadAutoSettleSnoozeEpoch(connection, tx, capture, policy, out var epoch) ||
            ReadAutoSettleSnoozeRow(connection, tx, ownerId) is not { State: SnoozeWoken, Wake: { } stamp } receipt ||
            receipt.Epoch != epoch || stamp < capture ||
            !TryReadSnoozeOwner(connection, tx, ownerId, expected: null, out var thread, out var state, out var rawDeadline) ||
            thread is null || state is null || rawDeadline is not null || !HasObservedAutoSettleSnoozeOwner(connection, tx, thread, capture)) return false;
        wake = stamp;
        return true;
    }

    public AutoSettleSnoozeWitness? ReadAutoSettleSnoozeWitness(ThreadRecord expected, ThreadUiState expectedUiState) =>
        ReadAutoSettleSnoozeObservation(expected, expectedUiState).Witness;

    /// <summary>Observe the displayed exact owner, state, and generation without changing storage.</summary>
    public AutoSettleSnoozeObservation ReadAutoSettleSnoozeObservation(ThreadRecord expected, ThreadUiState expectedUiState)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: true);
            if (!IsAutoSettleOrdinaryRoot(expected) || !IsSnoozeLifecyclePristine(expectedUiState))
            {
                if (!TryReadLegacySnoozeState(connection, tx, expected, out var legacy, out _)) return new(AutoSettleSnoozeObservationKind.Denied);
                return SameSnoozeState(legacy, expectedUiState)
                    ? new(AutoSettleSnoozeObservationKind.Unsupported, legacy)
                    : new(AutoSettleSnoozeObservationKind.Denied, RefreshableSnoozeState(legacy, expectedUiState));
            }
            if (!TryReadSnoozeOwner(connection, tx, expected.ThreadId, expected, out _, out var current, out var rawDeadline))
                return new(AutoSettleSnoozeObservationKind.Denied);
            if (!SameSnoozeState(current, expectedUiState))
                return new(AutoSettleSnoozeObservationKind.Denied, RefreshableSnoozeState(current, expectedUiState));
            if (rawDeadline is null || ReadAutoSettlePendingSnooze(connection, tx, expected.ThreadId, rawDeadline) is not { } receipt)
                return new(AutoSettleSnoozeObservationKind.Unsupported, current);
            return new(AutoSettleSnoozeObservationKind.Tracked, current, receipt.Witness);
        }
    }

    private static bool IsSnoozeLifecyclePristine(ThreadUiState? state) => state is null || state is
        { IsPinned: false, IsSettled: false, IsArchived: false, AutoSettleEnabled: true, WorktreePath: null, SettledAt: null };

    /// <summary>Write an observed ordinary snooze and return its exact generation atomically.
    /// Unsupported leaves storage untouched; existing non-observation routes remain available.</summary>
    public AutoSettleSnoozeObservation TryWriteObservedAutoSettleSnooze(ThreadRecord expected, ThreadUiState? priorState,
        DateTimeOffset until, DateTimeOffset now)
    {
        if (!IsAutoSettleOrdinaryRoot(expected) || !IsSnoozeLifecyclePristine(priorState))
            return new(AutoSettleSnoozeObservationKind.Unsupported, AllowsLegacyWake: true);
        if (until <= now || priorState?.SnoozedUntil == until) return new(AutoSettleSnoozeObservationKind.Denied);
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            if (!TryReadSnoozeOwner(connection, tx, expected.ThreadId, expected, out var currentThread, out var current, out _) ||
                currentThread is null || !SameSnoozeState(current, priorState)) return new(AutoSettleSnoozeObservationKind.Denied);
            if (!TryReadCurrentAutoSettleSnoozeEpoch(connection, tx, out _, out var capture, out _) || now < capture ||
                !HasObservedAutoSettleSnoozeOwner(connection, tx, currentThread, capture)) return new(AutoSettleSnoozeObservationKind.Unsupported, current);
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = current is null ? """
                INSERT INTO thread_ui_state(thread_id,is_pinned,is_settled,is_archived,snoozed_until,auto_settle)
                VALUES($id,0,0,0,$until,1);
                """ : "UPDATE thread_ui_state SET snoozed_until=$until WHERE thread_id=$id;";
            var raw = until.ToString("O", CultureInfo.InvariantCulture);
            cmd.Parameters.AddWithValue("$id", expected.ThreadId);
            cmd.Parameters.AddWithValue("$until", raw);
            if (cmd.ExecuteNonQuery() != 1) return new(AutoSettleSnoozeObservationKind.Denied);
            if (ReadAutoSettlePendingSnooze(connection, tx, expected.ThreadId, raw) is not { } receipt)
                return new(AutoSettleSnoozeObservationKind.Unsupported, current); // transaction rolls back, no partial write
            var applied = (current ?? new ThreadUiState(false, false, false, null, true, null, null, null)) with { SnoozedUntil = until };
            tx.Commit();
            return new(AutoSettleSnoozeObservationKind.Tracked, applied, receipt.Witness);
        }
    }

    /// <summary>Explicit user wake, valid only for the exact observed pending snooze generation.</summary>
    public ThreadUiState? TryWakeAutoSettleSidebarThread(ThreadRecord expected, ThreadUiState expectedUiState,
        AutoSettleSnoozeWitness witness, DateTimeOffset now) => WakeObservedOrLegacySnooze(expected, expectedUiState, witness, now);

    /// <summary>Preserve ordinary legacy/off wake without assigning automatic eligibility.
    /// A still-tracked receipt cannot bypass its required witness on this path.</summary>
    public ThreadUiState? TryWakeUnobservedSidebarThread(ThreadRecord expected, ThreadUiState expectedUiState, DateTimeOffset now) =>
        WakeObservedOrLegacySnooze(expected, expectedUiState, witness: null, now);

    private ThreadUiState? WakeObservedOrLegacySnooze(ThreadRecord expected, ThreadUiState expectedUiState,
        AutoSettleSnoozeWitness? witness, DateTimeOffset now)
    {
        var ordinary = IsAutoSettleOrdinaryRoot(expected) && IsSnoozeLifecyclePristine(expectedUiState);
        if (expectedUiState.SnoozedUntil is not { } deadline || witness is not null && (!ordinary || deadline <= now)) return null;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            ThreadUiState? current;
            string? rawDeadline;
            if (!(ordinary ? TryReadSnoozeOwner(connection, tx, expected.ThreadId, expected, out _, out current, out rawDeadline)
                    : TryReadLegacySnoozeState(connection, tx, expected, out current, out rawDeadline)) ||
                current is null || rawDeadline is null || !SameSnoozeState(current, expectedUiState)) return null;
            var prior = ordinary ? ReadAutoSettlePendingSnooze(connection, tx, expected.ThreadId, rawDeadline) : null;
            if (witness is null ? prior is not null : prior is null || !prior.Matches(witness) || now < prior.Capture) return null;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE thread_ui_state SET snoozed_until=NULL WHERE thread_id=$id AND snoozed_until=$deadline;";
            cmd.Parameters.AddWithValue("$id", expected.ThreadId);
            cmd.Parameters.AddWithValue("$deadline", rawDeadline);
            if (cmd.ExecuteNonQuery() != 1 || prior is not null && !TryRecordAutoSettleSnoozeWake(connection, tx, prior, now)) return null;
            tx.Commit();
            return current with { SnoozedUntil = null };
        }
    }
}
