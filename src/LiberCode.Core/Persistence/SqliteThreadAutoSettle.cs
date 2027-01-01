using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Read only the current sidebar preference owner, not the
    /// transcript or unrelated thread history. A true null result means a
    /// proven ordinary owner still uses the implicit default enabled state.</summary>
    public bool TryReadSidebarAutoSettleState(ThreadRecord expected, out ThreadUiState? state)
    {
        state = null;
        if (!IsSidebarAutoSettleIdentity(expected)) return false;
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: true);
            return TryReadSidebarAutoSettleState(connection, tx, expected, out state);
        }
    }

    /// <summary>An explicit per-thread toggle must not rewrite a stale sidebar
    /// lifecycle snapshot. Compare the exact owner and UI state under the write
    /// reservation; update only the preference column. It does not enroll,
    /// reopen, settle, or run anything.</summary>
    public bool TrySetSidebarAutoSettle(ThreadRecord expected, ThreadUiState? expectedState,
        bool enabled, out ThreadUiState? applied)
    {
        applied = null;
        if (!IsSidebarAutoSettleIdentity(expected) ||
            (expectedState?.AutoSettleEnabled ?? true) == enabled) return false;

        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var tx = connection.BeginTransaction(deferred: false);
            if (!TryReadSidebarAutoSettleState(connection, tx, expected, out var current) ||
                !SameSidebarAutoSettleState(current, expectedState) || current?.IsArchived == true) return false;

            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = current is null
                ? """
                  INSERT INTO thread_ui_state (thread_id,is_pinned,is_settled,is_archived,auto_settle)
                  VALUES ($id,0,0,0,$enabled);
                  """
                : """
                  UPDATE thread_ui_state SET auto_settle=$enabled
                  WHERE thread_id=$id AND typeof(auto_settle)='integer' AND auto_settle=$observed;
                  """;
            cmd.Parameters.AddWithValue("$id", expected.ThreadId);
            cmd.Parameters.AddWithValue("$enabled", enabled);
            if (current is not null) cmd.Parameters.AddWithValue("$observed", current.AutoSettleEnabled);
            if (cmd.ExecuteNonQuery() != 1) return false;

            // Existing lifecycle-observation triggers may retire eligibility
            // when this setting changes. They do not grant new eligibility.
            tx.Commit();
            applied = (current ?? new ThreadUiState(false, false, false, null, true, null, null, null))
                with { AutoSettleEnabled = enabled };
            return true;
        }
    }

    private static bool IsSidebarAutoSettleIdentity(ThreadRecord thread) =>
        thread.ThreadId is { Length: > 0 and <= 300 } && !thread.ThreadId.Any(char.IsControl) &&
        thread.ProjectId is { Length: > 0 and <= 300 } && !thread.ProjectId.Any(char.IsControl) &&
        thread.DeviceLabel == Environment.MachineName &&
        thread.LocalSideChatParentId is null && thread.ImportedConversation is null;

    private static bool SameSidebarAutoSettleState(ThreadUiState? left, ThreadUiState? right) =>
        left == right &&
        (left?.SnoozedUntil is not { } deadline || right?.SnoozedUntil is { } other && deadline.EqualsExact(other)) &&
        (left?.SettledAt is not { } settled || right?.SettledAt is { } stamp && settled.EqualsExact(stamp));

    private static bool TryReadSidebarAutoSettleState(SqliteConnection connection, SqliteTransaction tx,
        ThreadRecord expected, out ThreadUiState? state)
    {
        state = null;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT u.thread_id,u.is_pinned,u.is_settled,u.is_archived,u.snoozed_until,
                   u.auto_settle,u.sort_index,u.branch,u.worktree_path,u.settled_at,u.archived_at,
                   CASE WHEN t.is_pinned=0 AND t.is_settled=0
                          AND typeof(t.is_pinned)='integer' AND typeof(t.is_settled)='integer'
                          AND json_type(t.payload_json,'$.isPinned')='false'
                          AND json_type(t.payload_json,'$.isSettled')='false'
                          AND json_type(t.payload_json,'$.status')='integer'
                          AND json_extract(t.payload_json,'$.status')=$status
                          AND json_extract(t.payload_json,'$.forkedFrom') IS NULL
                          AND COALESCE(json_extract(t.payload_json,'$.isBorrowedWorktree'),0)=0
                          AND COALESCE(json_extract(t.payload_json,'$.importedOmittedMessageCount'),0)=0
                        THEN 1 ELSE 0 END
            FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.thread_id=$id AND t.project_id=$project
              AND CASE WHEN typeof(t.payload_json)='text' AND length(CAST(t.payload_json AS BLOB))<=4194304
                       AND json_valid(t.payload_json)
                  THEN json_type(t.payload_json,'$')='object'
                    AND json_type(t.payload_json,'$.threadId')='text'
                    AND json_type(t.payload_json,'$.projectId')='text'
                    AND json_extract(t.payload_json,'$.threadId')=$id
                    AND json_extract(t.payload_json,'$.projectId')=$project
                    AND json_type(t.payload_json,'$.deviceLabel')='text'
                    AND json_extract(t.payload_json,'$.deviceLabel')=$device
                    AND json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
                    AND json_extract(t.payload_json,'$.importedConversation') IS NULL
                    AND NOT EXISTS(SELECT 1 FROM json_each(t.payload_json) GROUP BY key HAVING COUNT(*)>1)
                  ELSE 0 END
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks WHERE child_id=$id)
              AND NOT EXISTS (
                SELECT 1 FROM app_settings p WHERE p.key=$projectSettings AND NOT
                  (CASE WHEN typeof(p.value)='text' AND length(CAST(p.value AS BLOB))<=65536 AND json_valid(p.value)
                    THEN json_type(p.value,'$')='object'
                      AND COALESCE(json_type(p.value,'$.remoteHost'),'null') IN ('null','text')
                      AND COALESCE(json_extract(p.value,'$.remoteHost'),'')=''
                      AND COALESCE(json_type(p.value,'$.archived'),'false')='false'
                      AND NOT EXISTS(SELECT 1 FROM json_each(p.value) GROUP BY key HAVING COUNT(*)>1)
                    ELSE 0 END))
              AND (u.thread_id IS NULL OR (
                typeof(u.is_pinned)='integer' AND u.is_pinned IN (0,1)
                AND typeof(u.is_settled)='integer' AND u.is_settled IN (0,1)
                AND typeof(u.is_archived)='integer' AND u.is_archived IN (0,1)
                AND typeof(u.auto_settle)='integer' AND u.auto_settle IN (0,1)
                AND (u.snoozed_until IS NULL OR (typeof(u.snoozed_until)='text' AND length(CAST(u.snoozed_until AS BLOB))<=64))
                AND typeof(u.sort_index) IN ('null','integer')
                AND (u.branch IS NULL OR (typeof(u.branch)='text' AND length(CAST(u.branch AS BLOB))<=8192))
                AND (u.worktree_path IS NULL OR (typeof(u.worktree_path)='text' AND length(CAST(u.worktree_path AS BLOB))<=8192))
                AND (u.settled_at IS NULL OR (typeof(u.settled_at)='text' AND length(CAST(u.settled_at AS BLOB))<=64))
                AND (u.archived_at IS NULL OR (u.is_archived=1 AND typeof(u.archived_at)='text'
                    AND length(CAST(u.archived_at AS BLOB))<=64))));
            """;
        cmd.Parameters.AddWithValue("$id", expected.ThreadId);
        cmd.Parameters.AddWithValue("$project", expected.ProjectId);
        cmd.Parameters.AddWithValue("$device", Environment.MachineName);
        cmd.Parameters.AddWithValue("$projectSettings", ProjectConfiguration.SettingKey(expected.ProjectId));
        cmd.Parameters.AddWithValue("$status", (int)expected.Status);

        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read()) return false;
            if (!row.IsDBNull(0))
            {
                var rank = row.IsDBNull(6) ? (long?)null : row.GetInt64(6);
                if (row.GetString(0) != expected.ThreadId || rank is < int.MinValue or > int.MaxValue ||
                    !TryReadSidebarAutoSettleStamp(row, 4, out var deadline) ||
                    !TryReadSidebarAutoSettleStamp(row, 9, out var settledAt) ||
                    !TryReadSidebarAutoSettleStamp(row, 10, out _) ||
                    settledAt is not null && !row.GetBoolean(2) && !row.GetBoolean(3)) return false;
                state = new ThreadUiState(row.GetBoolean(1), row.GetBoolean(2), row.GetBoolean(3), deadline,
                    row.GetBoolean(5), (int?)rank, row.IsDBNull(7) ? null : row.GetString(7),
                    row.IsDBNull(8) ? null : row.GetString(8)) { SettledAt = settledAt };
                return true;
            }

            if (row.GetInt64(11) != 1 || !IsAutoSettleOrdinaryRoot(expected)) return false;
        }
        return HasSidebarAutoSettleDefaultOwner(connection, tx, expected);
    }

    private static bool TryReadSidebarAutoSettleStamp(SqliteDataReader row, int ordinal, out DateTimeOffset? stamp)
    {
        stamp = null;
        if (row.IsDBNull(ordinal)) return true;
        if (!DateTimeOffset.TryParse(row.GetString(ordinal), CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            return false;
        stamp = value;
        return true;
    }

    private static bool HasSidebarAutoSettleDefaultOwner(SqliteConnection connection, SqliteTransaction tx,
        ThreadRecord expected)
    {
        var project = expected.ProjectId;
        if (!TryReadAutoSettleSetting(connection, tx, "project.location:" + project, 8192, out var location) ||
            string.IsNullOrWhiteSpace(location) || !Path.IsPathFullyQualified(location) || location.Any(char.IsControl) ||
            !TryReadAutoSettleSetting(connection, tx, "guest.local-project:" + project, 65536, out var guest) || guest is not null ||
            !TryReadAutoSettleSetting(connection, tx, "project.promoted-from:" + project, 65536, out var promoted) || promoted is not null ||
            !TryReadAutoSettleSetting(connection, tx, ProjectConfiguration.SettingKey(project), 65536, out var projectPolicy) ||
            !IsAutoSettleSafeProjectPolicy(projectPolicy)) return false;

        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT NOT EXISTS(SELECT 1 FROM delegated_tasks WHERE child_id=$id)
              AND NOT EXISTS(SELECT 1 FROM pending_thread_schedule_delete WHERE thread_id=$id)
              AND NOT EXISTS(SELECT 1 FROM managed_worktrees WHERE project_id=$project)
              AND NOT EXISTS(SELECT 1 FROM events WHERE thread_id=$id
                AND event_type IN ('thread.auto_settle_lifecycle_touched','thread.auto_settled_locally','thread.reopened_locally'));
            """;
        cmd.Parameters.AddWithValue("$id", expected.ThreadId);
        cmd.Parameters.AddWithValue("$project", project);
        return cmd.ExecuteScalar() is long admitted && admitted == 1;
    }
}
