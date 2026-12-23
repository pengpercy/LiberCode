using System.Text.Json;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record LocalSideQueuedFollowUp(string RunId, string Message);
public sealed record LocalSideQueuedFollowUpPreview(IReadOnlyList<LocalSideQueuedFollowUp> Rows, bool HasMore)
{
    public static LocalSideQueuedFollowUpPreview Empty { get; } = new([], false);
}

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Rechecks only the two already loaded rows before a local side-pane reveal.</summary>
    public bool CanRevealLocalSideChat(string parentId, string projectId, string childId)
    {
        using var connection = OpenSchemaReader(DatabasePath);
        return CanRevealLocalSideChat(connection, null, parentId, projectId, childId);
    }

    private static bool CanRevealLocalSideChat(SqliteConnection connection, SqliteTransaction? transaction,
        string parentId, string projectId, string childId)
    {
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandTimeout = 1;
        read.CommandText = """
            SELECT COUNT(*) FROM threads t
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE t.thread_id IN ($parent, $child) AND t.project_id = $project
              AND COALESCE(u.is_archived,0) = 0
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id)
              AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value)
                THEN COALESCE(json_extract(p.value,'$.archived'),0) = 0
                  AND COALESCE(json_extract(p.value,'$.remoteHost'),'') = '' ELSE 0 END
              AND CASE WHEN json_valid(t.payload_json) THEN
                json_extract(t.payload_json,'$.threadId') = t.thread_id
                AND json_extract(t.payload_json,'$.projectId') = $project
                AND CASE WHEN t.thread_id = $parent THEN json_extract(t.payload_json,'$.localSideChatParentId') IS NULL
                  ELSE json_extract(t.payload_json,'$.localSideChatParentId') = $parent
                    AND json_extract(t.payload_json,'$.forkedFrom') IS NULL END
                ELSE 0 END;
            """;
        read.Parameters.AddWithValue("$parent", parentId);
        read.Parameters.AddWithValue("$project", projectId);
        read.Parameters.AddWithValue("$child", childId);
        return read.ExecuteScalar() is 2L;
    }

    /// <summary>Reads only the exact local parent's unclaimed follow-ups to its side child.
    /// This projection does not claim, edit, cancel or dispatch a receipt.</summary>
    public LocalSideQueuedFollowUpPreview ReadLocalSideQueuedFollowUps(string parentId, string projectId, string childId)
    {
        const int maximumRows = 32;
        const int maximumPreview = 4096;
        using var connection = OpenSchemaReader(DatabasePath);
        using var snapshot = connection.BeginTransaction(deferred: true);
        if (!CanRevealLocalSideChat(connection, snapshot, parentId, projectId, childId))
            return LocalSideQueuedFollowUpPreview.Empty;

        // Reuse the existing target expression index. The owner check and
        // bounded receipt projection share one read snapshot.
        using var command = connection.CreateCommand();
        command.Transaction = snapshot;
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT CASE WHEN length(CAST(run_id AS BLOB)) <= 1024 THEN run_id END,
                   CASE WHEN length(CAST(json_extract(payload_json,'$.message') AS BLOB)) <= 400000
                        THEN json_extract(payload_json,'$.message') END
            FROM thread_deliveries
            WHERE json_valid(payload_json)
              AND json_extract(payload_json,'$.threadId') = $child
              AND json_extract(payload_json,'$.senderThreadId') = $parent
              AND json_extract(payload_json,'$.status') = $queued
              AND json_extract(payload_json,'$.delivery') = 'queued'
              AND json_extract(payload_json,'$.enforceLimits') = 0
              AND json_extract(payload_json,'$.freshContext') = 0
              AND json_extract(payload_json,'$.runId') = run_id
              AND json_type(payload_json,'$.queueOrder') = 'integer'
              AND json_type(payload_json,'$.message') = 'text'
              AND NOT EXISTS (SELECT 1 FROM threads
                WHERE thread_id IN ($parent,$child) AND CASE WHEN json_valid(payload_json)
                  THEN json_extract(payload_json,'$.importedConversation') IS NOT NULL ELSE 1 END)
            ORDER BY json_extract(payload_json,'$.queueOrder'), rowid
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$parent", parentId);
        command.Parameters.AddWithValue("$child", childId);
        command.Parameters.AddWithValue("$queued", (int)ThreadStatus.Queued);
        command.Parameters.AddWithValue("$limit", maximumRows + 1);
        using var reader = command.ExecuteReader();
        var rows = new List<LocalSideQueuedFollowUp>(maximumRows);
        while (reader.Read())
        {
            if (rows.Count == maximumRows) return new(rows.ToArray(), true);
            if (reader.IsDBNull(0) || reader.IsDBNull(1)) return LocalSideQueuedFollowUpPreview.Empty;
            var runId = reader.GetString(0);
            var text = reader.GetString(1);
            if (runId.Length is 0 or > 256 || text.Length is 0 or > 100_000 || string.IsNullOrWhiteSpace(text))
                return LocalSideQueuedFollowUpPreview.Empty;
            if (text.Length > maximumPreview)
            {
                var end = maximumPreview - 1;
                if (char.IsHighSurrogate(text[end - 1])) end--;
                text = text[..end] + "…";
            }
            rows.Add(new(runId, text));
        }
        return rows.Count == 0 ? LocalSideQueuedFollowUpPreview.Empty : new(rows.ToArray(), false);
    }

    /// <summary>Changes only an idle local side conversation's next selection.</summary>
    public ThreadRecord? TryCommitLocalSideChatModel(string parentId, string projectId, string childId,
        ModelSelection expected, ModelSelection selected)
    {
        if (string.IsNullOrWhiteSpace(selected.InstanceId) || string.IsNullOrWhiteSpace(selected.ModelId) ||
            selected.InstanceId != expected.InstanceId || selected.Driver != expected.Driver)
            return null;

        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            if (!CanRevealLocalSideChat(connection, transaction, parentId, projectId, childId) ||
                LoadThreadInternal(connection, transaction, parentId) is not { ImportedConversation: null } ||
                LoadThreadInternal(connection, transaction, childId) is not { ImportedConversation: null, IsSettled: false } child ||
                child.Selection != expected ||
                child.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or ThreadStatus.Failed or ThreadStatus.Cancelled))
                return null;

            using var check = connection.CreateCommand();
            check.Transaction = transaction;
            check.CommandText = """
                SELECT 1
                WHERE NOT EXISTS (SELECT 1 FROM thread_ui_state WHERE thread_id=$child AND is_settled<>0)
                  AND NOT EXISTS (SELECT 1 FROM composer_model_drafts WHERE thread_id=$child)
                  AND NOT EXISTS (SELECT 1 FROM composer_queue WHERE thread_id=$child)
                  AND NOT EXISTS (SELECT 1 FROM pending_thread_schedule_delete WHERE thread_id=$child)
                  AND NOT EXISTS (
                    SELECT 1 FROM thread_deliveries
                    WHERE json_extract(payload_json,'$.threadId')=$child
                      AND json_extract(payload_json,'$.status') IN ($queued,$starting,$running,$waiting))
                  AND NOT EXISTS (
                    SELECT 1 FROM app_settings p, json_each(p.value,'$.disabledProviderInstances') entry
                    WHERE p.key='project.settings:' || $project AND entry.value=$instance);
                """;
            check.Parameters.AddWithValue("$child", childId);
            check.Parameters.AddWithValue("$project", projectId);
            check.Parameters.AddWithValue("$instance", selected.InstanceId);
            check.Parameters.AddWithValue("$queued", (int)ThreadStatus.Queued);
            check.Parameters.AddWithValue("$starting", (int)ThreadStatus.Starting);
            check.Parameters.AddWithValue("$running", (int)ThreadStatus.Running);
            check.Parameters.AddWithValue("$waiting", (int)ThreadStatus.Waiting);
            if (check.ExecuteScalar() is null) return null;
            if (selected == expected) return child;
            var updated = SetComposerModelInTransaction(connection, transaction, child, selected);
            transaction.Commit();
            return updated;
        }
    }

    /// <summary>Creates an empty, explicitly bound side history without touching the origin conversation.</summary>
    public ThreadRecord? CreateLocalSideChat(string parentId, string projectId, string title, ModelSelection selection,
        RuntimeMode runtime, InteractionMode interaction)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            if (LoadThreadInternal(connection, transaction, parentId) is not { } parent ||
                parent.ThreadId != parentId || parent.ProjectId != projectId || parent.LocalSideChatParentId is not null ||
                parent.RuntimeMode != runtime) return null;
            using var scoped = connection.CreateCommand();
            scoped.Transaction = transaction;
            scoped.CommandText = """
                SELECT 1 FROM threads t
                LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
                LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
                WHERE t.thread_id = $parent AND COALESCE(u.is_archived,0) = 0
                  AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id)
                  AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value)
                    THEN COALESCE(json_extract(p.value,'$.archived'),0) = 0
                      AND COALESCE(json_extract(p.value,'$.remoteHost'),'') = '' ELSE 0 END;
                """;
            scoped.Parameters.AddWithValue("$parent", parentId);
            if (scoped.ExecuteScalar() is null) return null;
            var side = parent with
            {
                ThreadId = $"thread:{Guid.NewGuid():N}", LocalSideChatParentId = parentId, Title = title,
                Status = ThreadStatus.Idle, Selection = selection, RuntimeMode = parent.RuntimeMode, InteractionMode = interaction,
                UpdatedRelative = "刚刚", LastActivityAt = DateTimeOffset.UtcNow, IsPinned = false, IsSettled = false,
                ImportedConversation = null, ForkedFrom = null, Turns = [], ParticipatingDrivers = [selection.Driver]
            };
            var json = JsonSerializer.Serialize(side, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(connection, transaction, side, json);
            AppendEventInternal(connection, transaction, side.ThreadId, "thread.created", json);
            RebuildFtsInternal(connection, transaction, side);
            scoped.CommandText = """
                INSERT INTO thread_ui_state (thread_id, is_pinned, is_settled, is_archived, auto_settle, branch, worktree_path)
                SELECT $side, 0, 0, 0, 1, branch, worktree_path FROM thread_ui_state WHERE thread_id = $parent;
                """;
            scoped.Parameters.AddWithValue("$side", side.ThreadId);
            scoped.ExecuteNonQuery();
            transaction.Commit();
            return side;
        }
    }
}
