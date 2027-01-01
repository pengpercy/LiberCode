using System.Globalization;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string AutoSettleCaptureKey = "desktop.sidebar.auto-settle-capture.v1";
    private const string AutoSettleTouchedEvent = "thread.auto_settle_lifecycle_touched";
    private const string AutoSettledEvent = "thread.auto_settled_locally";

    // Native UI-state rows do not retain a snooze wake or a manual-settlement
    // override. Keep one durable exclusion receipt, not a new mutable clock,
    // for any lifecycle-touched owner. Normal rank insertion/reorder does not
    // count as a lifecycle change. Receipts share the existing event lifetime
    // (thread/project deletion already deletes these events atomically).
    private static readonly (string Name, string Sql)[] AutoSettleGuards =
    [
        ("auto_settle_touched_insert_v1", """
            CREATE TRIGGER auto_settle_touched_insert_v1 AFTER INSERT ON thread_ui_state
            WHEN (NEW.is_pinned <> 0 OR NEW.is_settled <> 0 OR NEW.is_archived <> 0
                OR NEW.snoozed_until IS NOT NULL OR NEW.auto_settle <> 1
                OR NEW.worktree_path IS NOT NULL OR NEW.settled_at IS NOT NULL OR NEW.archived_at IS NOT NULL)
            BEGIN
                INSERT INTO events(thread_id,event_type,occurred_at,payload_json)
                SELECT NEW.thread_id,'thread.auto_settle_lifecycle_touched',strftime('%Y-%m-%dT%H:%M:%fZ','now'),'{}'
                WHERE EXISTS (SELECT 1 FROM app_settings WHERE key='desktop.sidebar.auto-settle-capture.v1')
                  AND EXISTS (SELECT 1 FROM threads WHERE thread_id=NEW.thread_id)
                  AND NOT EXISTS (SELECT 1 FROM events WHERE thread_id=NEW.thread_id AND event_type='thread.auto_settle_lifecycle_touched');
            END
            """),
        ("auto_settle_touched_update_v1", """
            CREATE TRIGGER auto_settle_touched_update_v1 AFTER UPDATE ON thread_ui_state
            WHEN OLD.thread_id IS NOT NEW.thread_id OR OLD.is_pinned IS NOT NEW.is_pinned
                OR OLD.is_settled IS NOT NEW.is_settled OR OLD.is_archived IS NOT NEW.is_archived
                OR OLD.snoozed_until IS NOT NEW.snoozed_until OR OLD.auto_settle IS NOT NEW.auto_settle
                OR OLD.worktree_path IS NOT NEW.worktree_path OR OLD.settled_at IS NOT NEW.settled_at
                OR OLD.archived_at IS NOT NEW.archived_at
            BEGIN
                INSERT INTO events(thread_id,event_type,occurred_at,payload_json)
                SELECT NEW.thread_id,'thread.auto_settle_lifecycle_touched',strftime('%Y-%m-%dT%H:%M:%fZ','now'),'{}'
                WHERE EXISTS (SELECT 1 FROM app_settings WHERE key='desktop.sidebar.auto-settle-capture.v1')
                  AND EXISTS (SELECT 1 FROM threads WHERE thread_id=NEW.thread_id)
                  AND NOT EXISTS (SELECT 1 FROM events WHERE thread_id=NEW.thread_id AND event_type='thread.auto_settle_lifecycle_touched');
                INSERT INTO events(thread_id,event_type,occurred_at,payload_json)
                SELECT OLD.thread_id,'thread.auto_settle_lifecycle_touched',strftime('%Y-%m-%dT%H:%M:%fZ','now'),'{}'
                WHERE OLD.thread_id IS NOT NEW.thread_id
                  AND EXISTS (SELECT 1 FROM app_settings WHERE key='desktop.sidebar.auto-settle-capture.v1')
                  AND EXISTS (SELECT 1 FROM threads WHERE thread_id=OLD.thread_id)
                  AND NOT EXISTS (SELECT 1 FROM events WHERE thread_id=OLD.thread_id AND event_type='thread.auto_settle_lifecycle_touched');
            END
            """),
        ("auto_settle_touched_delete_v1", """
            CREATE TRIGGER auto_settle_touched_delete_v1 AFTER DELETE ON thread_ui_state
            BEGIN
                INSERT INTO events(thread_id,event_type,occurred_at,payload_json)
                SELECT OLD.thread_id,'thread.auto_settle_lifecycle_touched',strftime('%Y-%m-%dT%H:%M:%fZ','now'),'{}'
                WHERE EXISTS (SELECT 1 FROM app_settings WHERE key='desktop.sidebar.auto-settle-capture.v1')
                  AND EXISTS (SELECT 1 FROM threads WHERE thread_id=OLD.thread_id)
                  AND NOT EXISTS (SELECT 1 FROM events WHERE thread_id=OLD.thread_id AND event_type='thread.auto_settle_lifecycle_touched');
            END
            """)
    ];

    /// <summary>Commits an explicit policy change together with the lifecycle observation
    /// boundary. No guard creation or thread mutation happens in the unconfigured/off state.</summary>
    public bool TryWriteAutoSettlePolicy(string? expectedRaw, string nextRaw)
    {
        if (!AutoSettlePolicy.TryRead(expectedRaw, out var previous) ||
            !AutoSettlePolicy.TryRead(nextRaw, out var next) || next.Serialize() != nextRaw ||
            (previous.Days == next.Days && expectedRaw != nextRaw) ||
            (previous.Days != next.Days && previous.Revision == next.Revision) ||
            (previous.Enabled && next.Enabled && previous.EnrolledAtUtc != next.EnrolledAtUtc)) return false;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            if (!TryReadAutoSettleSetting(connection, tx, AutoSettlePolicy.SettingKey, 256, out var stored) || stored != expectedRaw)
                return false;
            if (stored == nextRaw)
                return !next.Enabled || ObserveAutoSettleGuards(connection, tx, createIfAllMissing: false) &&
                    TryReadAutoSettleCapture(connection, tx, out var sameCapture) && sameCapture >= next.EnrolledAtUtc;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            if (next.Enabled)
            {
                if (!ObserveAutoSettleGuards(connection, tx, createIfAllMissing: !previous.Enabled)) return false;
                if (!previous.Enabled)
                {
                    // Also record the actual installation boundary. Even an old
                    // imported/backdated policy cannot make pre-observation rows eligible.
                    var now = DateTimeOffset.UtcNow;
                    if (next.EnrolledAtUtc > now) return false;
                    cmd.CommandText = """
                        INSERT INTO app_settings(key,value) VALUES($key,$value)
                        ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                        """;
                    cmd.Parameters.AddWithValue("$key", AutoSettleCaptureKey);
                    cmd.Parameters.AddWithValue("$value", now.ToString("O", CultureInfo.InvariantCulture));
                    if (cmd.ExecuteNonQuery() != 1 || !EnableAutoSettleSnoozeObservation(connection, tx, now, next)) return false;
                }
                else if (!TryReadAutoSettleCapture(connection, tx, out var priorCapture) || priorCapture < next.EnrolledAtUtc) return false;
            }
            else
            {
                // Retire observation on disabling. Existing triggers become inert;
                // a future explicit enable establishes a fresh capture boundary.
                cmd.CommandText = "DELETE FROM app_settings WHERE key=$key;";
                cmd.Parameters.AddWithValue("$key", AutoSettleCaptureKey);
                cmd.ExecuteNonQuery();
                DisableAutoSettleSnoozeObservation(connection, tx);
            }
            cmd.Parameters.Clear();
            cmd.CommandText = """
                INSERT INTO app_settings(key,value) VALUES($key,$value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """;
            cmd.Parameters.AddWithValue("$key", AutoSettlePolicy.SettingKey);
            cmd.Parameters.AddWithValue("$value", nextRaw);
            if (cmd.ExecuteNonQuery() != 1) return false;
            tx.Commit();
            return true;
        }
    }

    private static bool ObserveAutoSettleGuards(SqliteConnection connection, SqliteTransaction tx, bool createIfAllMissing)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        var present = 0;
        foreach (var (name, sql) in AutoSettleGuards)
        {
            cmd.Parameters.Clear();
            cmd.CommandText = "SELECT sql FROM sqlite_schema WHERE type='trigger' AND name=$name;";
            cmd.Parameters.AddWithValue("$name", name);
            var found = cmd.ExecuteScalar();
            if (found is null) continue;
            if (found is not string actual || actual != sql) return false;
            present++;
        }
        if (present == AutoSettleGuards.Length) return true;
        if (!createIfAllMissing || present != 0) return false;
        cmd.Parameters.Clear();
        foreach (var (_, sql) in AutoSettleGuards)
        {
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        return ObserveAutoSettleGuards(connection, tx, createIfAllMissing: false);
    }

    private static bool TryReadAutoSettleSetting(SqliteConnection connection, SqliteTransaction tx,
        string key, int maxBytes, out string? value)
    {
        value = null;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT CASE WHEN typeof(value)='text' AND length(CAST(value AS BLOB)) <= $max THEN value END FROM app_settings WHERE key=$key;";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$max", maxBytes);
        using var row = cmd.ExecuteReader();
        if (!row.Read()) return true;
        if (row.IsDBNull(0)) return false;
        value = row.GetString(0);
        return true;
    }

    private static bool TryReadAutoSettleCapture(SqliteConnection connection, SqliteTransaction tx, out DateTimeOffset capture)
    {
        capture = default;
        return TryReadAutoSettleSetting(connection, tx, AutoSettleCaptureKey, 64, out var raw) &&
            DateTimeOffset.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out capture) &&
            capture.Offset == TimeSpan.Zero && raw == capture.ToString("O", CultureInfo.InvariantCulture);
    }

    /// <summary>Reads the exact durable ordinary owner with a bounded payload.
    /// The active desktop completion projection stamps its own clock, so this observation
    /// may reconcile only that timestamp difference, not a different turn or route.
    /// The caller must check both clocks and pass this fresh candidate to the strict CAS.</summary>
    public ThreadRecord? ReadAutoSettleCandidate(ThreadRecord expected)
    {
        if (!IsAutoSettleOrdinaryRoot(expected) || expected.LastActivityAt is null) return null;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT payload_json FROM threads WHERE thread_id=$id AND project_id=$project
                  AND typeof(is_pinned)='integer' AND is_pinned=0
                  AND typeof(is_settled)='integer' AND is_settled=0
                  AND typeof(payload_json)='text' AND length(CAST(payload_json AS BLOB))<=4194304;
                """;
            cmd.Parameters.AddWithValue("$id", expected.ThreadId);
            cmd.Parameters.AddWithValue("$project", expected.ProjectId);
            return cmd.ExecuteScalar() is string raw ? DecodeAutoSettleThread(raw, expected, exactActivity: false) : null;
        }
    }

    /// <summary>Sets only the local sidebar settlement projection, after the caller has
    /// confirmed the current inactive desktop owner (no live terminal, pending local run,
    /// question, schedule, or other in-memory authority). The persisted policy and owner
    /// are independently rechecked under one SQLite write reservation.</summary>
    public ThreadUiState? TryAutoSettleThread(ThreadRecord expected, ThreadUiState? expectedUiState,
        string expectedPolicyRaw, DateTimeOffset now)
    {
        if (!AutoSettlePolicy.TryRead(expectedPolicyRaw, out var policy) || !policy.Enabled ||
            !IsAutoSettleOrdinaryRoot(expected) || expected.LastActivityAt is not { } lastActivity ||
            !policy.TryGetInactivityAnchor(lastActivity, now, out _) || !IsAutoSettlePristineUi(expectedUiState)) return null;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            if (!TryReadAutoSettleSetting(connection, tx, AutoSettlePolicy.SettingKey, 256, out var raw) || raw != expectedPolicyRaw ||
                !ObserveAutoSettleGuards(connection, tx, createIfAllMissing: false) ||
                !TryReadAutoSettleCapture(connection, tx, out var capture) || capture > now || capture < policy.EnrolledAtUtc ||
                !TryReadAutoSettleOwner(connection, tx, expected, expectedUiState, out var currentUi, out var touched) ||
                !TryReadAutoSettleActivity(connection, tx, expected, capture, out var observedActivity)) return null;

            // The original lifecycle fence still denies all touched owners unless
            // a native wake entry point proved an exact snooze-only transition in
            // the current explicitly enabled observation epoch. Generic clears,
            // earlier observation epochs and unknown histories never re-enter.
            if (touched)
            {
                if (currentUi is null || !TryReadAutoSettleSnoozeWake(connection, tx, expected.ThreadId, capture, policy,
                        out var wake)) return null;
                if (wake > observedActivity) observedActivity = wake;
            }
            if (!policy.TryGetInactivityAnchor(observedActivity, now, out var anchor)) return null;

            var next = (currentUi ?? new ThreadUiState(false, false, false, null, true, null, null, null)) with
            { IsSettled = true, SettledAt = anchor };
            using var write = connection.CreateCommand();
            write.Transaction = tx;
            // Preserve every non-settlement field in an existing row. An
            // absent row may be inserted only after the exact absence check.
            write.CommandText = currentUi is null ? """
                INSERT INTO thread_ui_state(thread_id,is_pinned,is_settled,is_archived,snoozed_until,auto_settle,sort_index,branch,worktree_path,settled_at)
                VALUES($id,0,1,0,NULL,1,NULL,NULL,NULL,$anchor);
                """ : """
                UPDATE thread_ui_state SET is_settled=1, settled_at=$anchor WHERE thread_id=$id;
                """;
            write.Parameters.AddWithValue("$id", expected.ThreadId);
            write.Parameters.AddWithValue("$anchor", anchor.ToString("O", CultureInfo.InvariantCulture));
            if (write.ExecuteNonQuery() != 1) return null;
            write.Parameters.Clear();
            write.CommandText = """
                INSERT INTO events(thread_id,event_type,occurred_at,payload_json) VALUES($id,$type,$now,'{}');
                """;
            write.Parameters.AddWithValue("$id", expected.ThreadId);
            write.Parameters.AddWithValue("$type", AutoSettledEvent);
            write.Parameters.AddWithValue("$now", now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            if (write.ExecuteNonQuery() != 1) return null;
            tx.Commit();
            return next;
        }
    }

    private static bool IsAutoSettleOrdinaryRoot(ThreadRecord thread) =>
        thread.ThreadId is { Length: > 0 and <= 300 } && !thread.ThreadId.Any(char.IsControl) &&
        thread.ProjectId is { Length: > 0 and <= 300 } && !thread.ProjectId.Any(char.IsControl) &&
        thread.ProjectId is not "default-workspace" && thread.ProjectId != ScratchProjectIdentity.Id &&
        thread.DeviceLabel == Environment.MachineName && !thread.IsPinned && !thread.IsSettled &&
        thread.LocalSideChatParentId is null && thread.ImportedConversation is null && thread.ForkedFrom is null &&
        !thread.IsBorrowedWorktree && thread.ImportedOmittedMessageCount == 0 && thread.Turns is not null &&
        thread.Selection is not null && thread.Turns.All(turn => turn is not null && !string.IsNullOrEmpty(turn.TurnId)) &&
        thread.Status is ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or ThreadStatus.Failed or ThreadStatus.Cancelled;

    private static bool IsAutoSettlePristineUi(ThreadUiState? state) => state is null || state is
    { IsPinned: false, IsSettled: false, IsArchived: false, SnoozedUntil: null, AutoSettleEnabled: true, WorktreePath: null, SettledAt: null };

    private static bool TryReadAutoSettleOwner(SqliteConnection connection, SqliteTransaction tx,
        ThreadRecord expected, ThreadUiState? expectedUiState, out ThreadUiState? currentUi, out bool touched)
    {
        currentUi = null;
        touched = false;
        var project = expected.ProjectId;
        if (!TryReadAutoSettleSetting(connection, tx, "project.location:" + project, 8192, out var location) ||
            string.IsNullOrWhiteSpace(location) || !Path.IsPathFullyQualified(location) || location.Any(char.IsControl) ||
            !TryReadAutoSettleSetting(connection, tx, "guest.local-project:" + project, 65536, out var guest) || guest is not null ||
            !TryReadAutoSettleSetting(connection, tx, "project.promoted-from:" + project, 65536, out var promoted) || promoted is not null ||
            !TryReadAutoSettleSetting(connection, tx, ProjectConfiguration.SettingKey(project), 65536, out var projectPolicy) ||
            !IsAutoSettleSafeProjectPolicy(projectPolicy) ||
            !TryReadAutoSettleSetting(connection, tx, ProjectConfiguration.GlobalActionsKey, 65536, out var globalPolicy) ||
            !IsAutoSettleSafeProjectPolicy(globalPolicy)) return false;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT t.payload_json, u.thread_id, u.is_pinned, u.is_settled, u.is_archived,
                   u.snoozed_until, u.auto_settle, u.sort_index, u.branch, u.worktree_path, u.settled_at, u.archived_at,
                   EXISTS (SELECT 1 FROM events e WHERE e.thread_id=$id AND e.event_type=$touch)
            FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.thread_id=$id AND t.project_id=$project AND t.is_pinned=0 AND t.is_settled=0
              AND typeof(t.is_pinned)='integer' AND typeof(t.is_settled)='integer'
              AND (u.thread_id IS NULL OR (typeof(u.is_pinned)='integer' AND typeof(u.is_settled)='integer'
                  AND typeof(u.is_archived)='integer' AND typeof(u.auto_settle)='integer'
                  AND typeof(u.sort_index) IN ('null','integer') AND typeof(u.branch) IN ('null','text')))
              AND length(CAST(t.payload_json AS BLOB)) <= 4194304 AND json_valid(t.payload_json)
              AND NOT EXISTS (SELECT 1 FROM composer_queue WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM composer_model_drafts WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM composer_stash WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM composer_terminal_references WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM composer_review_draft_references WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM provider_start_receipts WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks WHERE child_id=$id OR parent_id=$id)
              AND NOT EXISTS (SELECT 1 FROM pending_thread_schedule_delete WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM local_issue_thread_links WHERE thread_id=$id)
              AND NOT EXISTS (SELECT 1 FROM managed_worktrees WHERE project_id=$project)
              AND NOT EXISTS (SELECT 1 FROM thread_deliveries d WHERE CASE WHEN json_valid(d.payload_json)
                  THEN json_extract(d.payload_json,'$.threadId')=$id OR json_extract(d.payload_json,'$.senderThreadId')=$id
                  ELSE 1 END)
              AND NOT EXISTS (SELECT 1 FROM threads child WHERE child.project_id=$project AND child.thread_id<>$id AND
                  CASE WHEN json_valid(child.payload_json) THEN json_extract(child.payload_json,'$.localSideChatParentId')=$id ELSE 1 END)
              AND NOT EXISTS (SELECT 1 FROM events e WHERE e.thread_id=$id AND
                  e.event_type IN ($settled,'thread.reopened_locally'));
            """;
        cmd.Parameters.AddWithValue("$id", expected.ThreadId);
        cmd.Parameters.AddWithValue("$project", project);
        cmd.Parameters.AddWithValue("$touch", AutoSettleTouchedEvent);
        cmd.Parameters.AddWithValue("$settled", AutoSettledEvent);
        using var row = cmd.ExecuteReader();
        if (!row.Read() || row.IsDBNull(0) || DecodeAutoSettleThread(row.GetString(0), expected, exactActivity: true) is null) return false;
        touched = row.GetInt64(12) != 0;
        if (row.IsDBNull(1)) return expectedUiState is null;
        if (row.GetString(1) != expected.ThreadId || row.GetInt64(2) != 0 || row.GetInt64(3) != 0 || row.GetInt64(4) != 0 ||
            !row.IsDBNull(5) || row.GetInt64(6) != 1 || !row.IsDBNull(9) || !row.IsDBNull(10) || !row.IsDBNull(11)) return false;
        long? rank = row.IsDBNull(7) ? null : row.GetInt64(7);
        if (rank is < int.MinValue or > int.MaxValue) return false;
        currentUi = new(false, false, false, null, true, (int?)rank,
            row.IsDBNull(8) ? null : row.GetString(8), null);
        return currentUi == expectedUiState;
    }

    private static ThreadRecord? DecodeAutoSettleThread(string raw, ThreadRecord expected, bool exactActivity)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("lastActivityAt", out var activity) ||
                activity.ValueKind != JsonValueKind.String || !activity.TryGetDateTimeOffset(out var persisted) ||
                exactActivity && persisted != expected.LastActivityAt || !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number ||
                !root.TryGetProperty("isPinned", out var pinned) || pinned.ValueKind != JsonValueKind.False ||
                !root.TryGetProperty("isSettled", out var settled) || settled.ValueKind != JsonValueKind.False) return null;
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!fields.Add(property.Name)) return null;
            var current = JsonSerializer.Deserialize(raw, LiberCodeJsonContext.Default.ThreadRecord);
            return current is not null && IsAutoSettleOrdinaryRoot(current) && current.ThreadId == expected.ThreadId &&
                current.ProjectId == expected.ProjectId && current.Status == expected.Status && current.Selection == expected.Selection &&
                current.LastActivityAt == persisted &&
                current.Turns.Count == expected.Turns.Count && current.Turns.LastOrDefault()?.TurnId == expected.Turns.LastOrDefault()?.TurnId &&
                current.Turns.All(turn => !turn.IsInherited && turn.Execution?.Status is null or ThreadStatus.Completed or
                    ThreadStatus.Interrupted or ThreadStatus.Failed or ThreadStatus.Cancelled) ? current : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    // Unknown, malformed or action-bearing configuration cannot establish a
    // passive ordinary root. Refuse even manual action descriptors here; no
    // configured actions or repository scripts are evaluated by this service.
    private static bool IsAutoSettleSafeProjectPolicy(string? raw)
    {
        if (raw is null) return true;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
                if (!fields.Add(property.Name)) return false;
            var value = JsonSerializer.Deserialize(raw, ProjectConfigurationJson.Default.ProjectConfiguration);
            return value is not null && (value.UnknownOptions?.Count ?? 0) == 0 &&
                string.IsNullOrEmpty(value.RemoteHost) && !value.Archived &&
                value.Workspace is null or "" or "local" &&
                value.WorktreeIdleDays == 0 && value.WorktreeSettledDays == 0 && !value.CleanupDeletedWorktrees &&
                !value.CleanupIntegratedWorktrees && !value.CleanupUnchangedWorktrees && value.Actions is { Length: 0 };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    private static bool TryReadAutoSettleActivity(SqliteConnection connection, SqliteTransaction tx,
        ThreadRecord expected, DateTimeOffset capture, out DateTimeOffset observedActivity)
    {
        observedActivity = expected.LastActivityAt!.Value;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        // Require exactly one normal creation receipt, written after actual
        // observation began. No historic row can be assumed untouched.
        cmd.CommandText = """
            SELECT occurred_at,
                   CASE WHEN json_valid(payload_json) THEN json_extract(payload_json,'$.threadId') END,
                   CASE WHEN json_valid(payload_json) THEN json_extract(payload_json,'$.projectId') END
            FROM events WHERE thread_id=$id AND event_type='thread.created' ORDER BY sequence LIMIT 2;
            """;
        cmd.Parameters.AddWithValue("$id", expected.ThreadId);
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read() || !TryReadAutoSettleEventTime(row.GetString(0), out var created) || created < capture ||
                row.IsDBNull(1) || row.GetString(1) != expected.ThreadId ||
                row.IsDBNull(2) || row.GetString(2) != expected.ProjectId || row.Read()) return false;
            if (created > observedActivity) observedActivity = created;
        }
        cmd.CommandText = """
            SELECT occurred_at, CASE WHEN json_valid(payload_json) THEN json_extract(payload_json,'$.turnId') END
            FROM events WHERE thread_id=$id AND event_type='turn.completed' ORDER BY sequence DESC LIMIT 1;
            """;
        using var completion = cmd.ExecuteReader();
        if (!completion.Read()) return expected.Turns.Count == 0;
        if (expected.Turns.Count == 0 || completion.IsDBNull(1) || completion.GetString(1) != expected.Turns[^1].TurnId ||
            !TryReadAutoSettleEventTime(completion.GetString(0), out var completed) || completed < capture) return false;
        if (completed > observedActivity) observedActivity = completed;
        return true;
    }

    private static bool TryReadAutoSettleEventTime(string raw, out DateTimeOffset value) =>
        DateTimeOffset.TryParseExact(raw, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out value) && value.Offset == TimeSpan.Zero;
}
