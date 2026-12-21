using System.Globalization;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const string SidebarReopenedEventType = "thread.reopened_locally";

    public bool TryReopenSidebarThread(ThreadRecord thread, DateTimeOffset expectedSettledAt,
        DateTimeOffset reopenedAt) =>
        TryReopenSidebarThread(thread, expectedSettledAt, reopenedAt, out _);

    public bool TryReopenSidebarThread(ThreadRecord thread, DateTimeOffset expectedSettledAt,
        DateTimeOffset reopenedAt, out ThreadUiState? state)
    {
        state = null;
        if (!thread.IsSettled || thread.IsPinned || thread.LocalSideChatParentId is not null ||
            thread.ImportedConversation is not null || thread.ForkedFrom is not null || thread.IsBorrowedWorktree ||
            thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                ThreadStatus.Failed or ThreadStatus.Cancelled))
            return false;

        lock (_sync)
        {
            using var db = OpenConnection();
            db.DefaultTimeout = 1;
            using var tx = db.BeginTransaction(deferred: false);
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT u.settled_at, json_extract(t.payload_json, '$.turns[#-1].turnId'),
                       u.auto_settle, u.sort_index, u.branch, u.worktree_path
                FROM threads t
                JOIN thread_ui_state u ON u.thread_id = t.thread_id
                LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
                WHERE t.thread_id = $id AND t.project_id = $project
                  AND u.is_settled = 1 AND u.is_pinned = 0 AND u.is_archived = 0 AND u.snoozed_until IS NULL
                  AND json_extract(t.payload_json, '$.status') = $status
                  AND json_extract(t.payload_json, '$.localSideChatParentId') IS NULL
                  AND json_extract(t.payload_json, '$.importedConversation') IS NULL
                  AND json_extract(t.payload_json, '$.forkedFrom') IS NULL
                  AND COALESCE(json_extract(t.payload_json, '$.isBorrowedWorktree'), 0) = 0
                  AND (p.value IS NULL OR (COALESCE(json_extract(p.value, '$.archived'), 0) = 0
                      AND COALESCE(json_extract(p.value, '$.remoteHost'), '') = ''))
                  AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id);
                """;
            cmd.Parameters.AddWithValue("$id", thread.ThreadId);
            cmd.Parameters.AddWithValue("$project", thread.ProjectId);
            cmd.Parameters.AddWithValue("$status", (int)thread.Status);
            ThreadUiState next;
            using (var reader = cmd.ExecuteReader())
            {
                // The persisted settled stamp is an optimistic check, not a
                // generation identifier. Never synthesize it for legacy rows.
                if (!reader.Read() || reader.IsDBNull(0) || !TryReadSidebarTimestamp(reader.GetString(0), out var stamp) ||
                    stamp != expectedSettledAt)
                    return false;
                // The warm view and SQLite stamp LastActivityAt independently
                // at completion. Compare the persisted turn identity instead.
                var latestTurnId = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (!string.Equals(latestTurnId, thread.Turns.LastOrDefault()?.TurnId, StringComparison.Ordinal))
                    return false;
                next = new(false, false, false, null, reader.GetBoolean(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5));
            }

            // BEGIN IMMEDIATE keeps the checked row stable between the read,
            // this narrow update and the receipt append, across connections.
            cmd.Parameters.Clear();
            cmd.CommandText = "UPDATE thread_ui_state SET is_settled = 0, settled_at = NULL WHERE thread_id = $id;";
            cmd.Parameters.AddWithValue("$id", thread.ThreadId);
            if (cmd.ExecuteNonQuery() != 1) return false;
            cmd.CommandText = """
                INSERT INTO events (thread_id, event_type, occurred_at, payload_json)
                VALUES ($id, $type, $at, '{}');
                """;
            cmd.Parameters.AddWithValue("$type", SidebarReopenedEventType);
            cmd.Parameters.AddWithValue("$at", reopenedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            if (cmd.ExecuteNonQuery() != 1) return false;
            tx.Commit();
            state = next;
            return true;
        }
    }

    public DateTimeOffset? ReadSidebarReopenedAt(string threadId)
    {
        using var db = OpenConnection();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT occurred_at FROM events WHERE thread_id = $id AND event_type = $type
            ORDER BY sequence DESC LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", threadId);
        cmd.Parameters.AddWithValue("$type", SidebarReopenedEventType);
        return cmd.ExecuteScalar() is string value && TryReadSidebarTimestamp(value, out var reopenedAt)
            ? reopenedAt : null;
    }

    private static bool TryReadSidebarTimestamp(string value, out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp);
}
