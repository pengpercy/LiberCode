using System.Diagnostics;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    internal sealed record ManagedDelegationSource(string Json, ManagedProjectWorktree Workspace);

    internal ManagedDelegationSource? ReadManagedDelegationSource(string threadId, string projectId, string directory)
    {
        using var conn = OpenConnection();
        return ReadManagedDelegationSource(conn, null, threadId, projectId, directory);
    }

    private static ManagedDelegationSource? ReadManagedDelegationSource(SqliteConnection conn, SqliteTransaction? txn,
        string threadId, string projectId, string directory)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = txn;
        cmd.CommandText = """
            SELECT w.payload_json, location.value, config.value, u.branch
            FROM threads t JOIN thread_ui_state u ON u.thread_id = t.thread_id
            JOIN app_settings location ON location.key = 'project.location:' || t.project_id
            LEFT JOIN app_settings config ON config.key = 'project.settings:' || t.project_id
            JOIN managed_worktrees w ON w.project_id = t.project_id AND w.workspace_path = u.worktree_path
            WHERE t.thread_id = $thread AND t.project_id = $project AND u.worktree_path = $path AND u.is_archived = 0;
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$path", directory);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(3)) return null;
        var payload = reader.GetString(0);
        if (ParseManagedWorktree(payload) is not { Host: null, UsesCustomLayout: false } workspace ||
            !Path.IsPathFullyQualified(workspace.ProjectRoot) || workspace.ProjectRoot != reader.GetString(1) ||
            workspace.ProjectPath != directory || workspace.Branch != reader.GetString(3)) return null;
        if (!reader.IsDBNull(2))
        {
            try
            {
                if (JsonSerializer.Deserialize(reader.GetString(2), ProjectConfigurationJson.Default.ProjectConfiguration)
                    is not { Archived: false, RemoteHost: null or "" }) return null;
            }
            catch (JsonException) { return null; }
        }
        return new(payload, workspace);
    }

    internal sealed record NamedLocalDelegationSource(string Root, string ConfigurationJson, string? Branch,
        RuntimeMode RuntimeMode, InteractionMode InteractionMode);

    internal (bool Applies, NamedLocalDelegationSource? Source) ReadNamedLocalDelegationSource(string projectId, string directory, DelegatedTaskRecord task)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: true);
        var captured = ReadNamedLocalDelegationSource(conn, tx, projectId, directory, task);
        tx.Commit();
        return captured;
    }

    private static (bool Applies, NamedLocalDelegationSource? Source) ReadNamedLocalDelegationSource(SqliteConnection conn, SqliteTransaction tx,
        string projectId, string directory, DelegatedTaskRecord task)
    {
        if (!Path.IsPathFullyQualified(directory) || task.IsNative || !task.IsActive ||
            task.Isolation != DelegationIsolation.Worktree || task.WorktreePath is not null ||
            task.ChildThreadId is not { Length: > 0 } || task.RuntimeCeiling is not { } ceiling)
            return default;
        using var query = conn.CreateCommand();
        query.Transaction = tx;
        query.CommandText = """
            SELECT location.value, config.value, u.branch, COALESCE(u.is_archived,0), u.worktree_path
            FROM threads t
            JOIN app_settings location ON location.key = 'project.location:' || t.project_id
            JOIN app_settings config ON config.key = 'project.settings:' || t.project_id
            LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
            WHERE t.thread_id = $thread AND t.project_id = $project
              AND location.value = $directory COLLATE BINARY
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id);
            """;
        query.Parameters.AddWithValue("$thread", task.ParentThreadId);
        query.Parameters.AddWithValue("$project", projectId);
        query.Parameters.AddWithValue("$directory", directory);
        string root, json;
        string? branch;
        bool unavailable, namedElsewhere;
        using (var row = query.ExecuteReader())
        {
            if (!row.Read()) return default;
            root = row.GetString(0);
            json = row.GetString(1);
            branch = row.IsDBNull(2) || row.GetString(2).Length == 0 ? null : row.GetString(2);
            unavailable = row.GetBoolean(3);
            namedElsewhere = !row.IsDBNull(4) && row.GetString(4).Length != 0;
        }
        try
        {
            var configuration = JsonSerializer.Deserialize(json, ProjectConfigurationJson.Default.ProjectConfiguration);
            if (configuration is null) return (true, null);
            if (configuration.Folders is not { Length: > 0 }) return default;
            if (unavailable || namedElsewhere || configuration.Archived ||
                !string.IsNullOrEmpty(configuration.RemoteHost) || configuration.IsProviderDisabled(task.Selection.InstanceId))
                return (true, null);
        }
        catch (JsonException) { return (true, null); }

        if (LoadThreadInternal(conn, tx, task.ParentThreadId) is not
                { ImportedConversation: null, IsBorrowedWorktree: false, LocalSideChatParentId: null } parent ||
            parent.ProjectId != projectId || ceiling > parent.RuntimeMode ||
            task.InteractionCeiling == InteractionMode.Default && parent.InteractionMode == InteractionMode.Plan)
            return (true, null);
        return (true, new(root, json, branch, parent.RuntimeMode, parent.InteractionMode));
    }

    internal bool TryBindNamedLocalDelegation(string projectId, string directory, NamedLocalDelegationSource expected,
        ManagedProjectWorktree child, DelegatedTaskRecord oldTask, DelegatedTaskRecord ready) =>
        TryBindVerifiedDelegation(projectId, child, oldTask, ready, (conn, tx) =>
        {
            if (ReadNamedLocalDelegationSource(conn, tx, projectId, directory, oldTask).Source != expected) return false;
            using var query = conn.CreateCommand();
            query.Transaction = tx;
            query.CommandText = """
                SELECT 1 WHERE NOT EXISTS (
                    SELECT 1 FROM thread_ui_state WHERE thread_id = $child
                       AND (is_archived <> 0 OR NULLIF(worktree_path,'') IS NOT NULL));
                """;
            query.Parameters.AddWithValue("$child", oldTask.ChildThreadId!);
            return query.ExecuteScalar() is not null;
        });

    internal bool TryBindManagedDelegation(string projectId, string parentDirectory, ManagedDelegationSource expected,
        ManagedProjectWorktree child, DelegatedTaskRecord oldTask, DelegatedTaskRecord ready) =>
        TryBindVerifiedDelegation(projectId, child, oldTask, ready, (conn, tx) =>
            ReadManagedDelegationSource(conn, tx, oldTask.ParentThreadId, projectId, parentDirectory)?.Json == expected.Json);

    private bool TryBindVerifiedDelegation(string projectId, ManagedProjectWorktree child, DelegatedTaskRecord oldTask,
        DelegatedTaskRecord ready, Func<SqliteConnection, SqliteTransaction, bool> scopeMatches)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction(deferred: false);
            if (!scopeMatches(conn, tx)) return false;
            if (LoadThreadInternal(conn, tx, oldTask.ParentThreadId) is not { ImportedConversation: null } parent ||
                parent.ProjectId != projectId || LoadThreadInternal(conn, tx, oldTask.ChildThreadId!) is not { ImportedConversation: null } thread ||
                thread.ProjectId != projectId || oldTask.RuntimeCeiling is not { } runtime || runtime > parent.RuntimeMode ||
                oldTask.InteractionCeiling == InteractionMode.Default && parent.InteractionMode == InteractionMode.Plan)
                return false;
            using (var update = conn.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = """
                    UPDATE delegated_tasks SET payload_json = $ready
                    WHERE task_id = $task AND parent_id = $parent AND child_id = $child AND payload_json = $before
                      AND NOT EXISTS (SELECT 1 FROM thread_ui_state u WHERE u.thread_id = $child AND u.is_archived != 0);
                    """;
                update.Parameters.AddWithValue("$task", oldTask.TaskId);
                update.Parameters.AddWithValue("$parent", oldTask.ParentThreadId);
                update.Parameters.AddWithValue("$child", oldTask.ChildThreadId!);
                update.Parameters.AddWithValue("$before", JsonSerializer.Serialize(oldTask, DelegationJsonContext.Default.DelegatedTaskRecord));
                update.Parameters.AddWithValue("$ready", JsonSerializer.Serialize(ready, DelegationJsonContext.Default.DelegatedTaskRecord));
                if (update.ExecuteNonQuery() != 1) return false;
            }
            using (var insert = conn.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO managed_worktrees(workspace_path, project_id, payload_json) VALUES($path, $project, $payload)
                    ON CONFLICT(workspace_path) DO NOTHING;
                    """;
                insert.Parameters.AddWithValue("$project", projectId);
                insert.Parameters.AddWithValue("$path", child.ProjectPath);
                insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(child, ManagedWorkspaceJson.Default.ManagedProjectWorktree));
                if (insert.ExecuteNonQuery() != 1) return false;
            }
            tx.Commit();
            return true;
        }
    }

    internal IReadOnlyList<DelegatedTaskRecord> ReadDelegatedTasks()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT task_id, parent_id, payload_json FROM delegated_tasks;";
        using var reader = cmd.ExecuteReader();
        var rows = new List<DelegatedTaskRecord>();
        var unreadable = 0;
        while (reader.Read())
        {
            if (DecodeDelegatedTask(reader.GetString(2), reader.GetString(0), reader.GetString(1)) is { } row)
                rows.Add(row);
            else unreadable++;
        }
        if (unreadable > 0)
            Trace.TraceWarning("Skipped {0} unreadable delegation records; stored data was not modified.", unreadable);
        return rows;
    }

    private static DelegatedTaskRecord? DecodeDelegatedTask(string payload, string taskId, string parentId)
    {
        try
        {
            var row = JsonSerializer.Deserialize(payload, DelegationJsonContext.Default.DelegatedTaskRecord);
            // The relational keys, not a damaged payload, identify a task and its owner.
            return row is not null && row.TaskId == taskId && row.ParentThreadId == parentId &&
                row.Selection is not null && Enum.IsDefined(row.State) ? row : null;
        }
        catch (JsonException) { return null; }
    }

    internal void CreateDelegatedChild(ThreadRecord child, DelegatedTaskRecord task)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            var json = JsonSerializer.Serialize(child, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, child, json);
            RebuildFtsInternal(conn, tx, child);
            AppendEventInternal(conn, tx, child.ThreadId, "thread.created", json);
            UpsertDelegation(conn, tx, task);
            tx.Commit();
        }
    }

    internal void WriteDelegatedTask(DelegatedTaskRecord task, bool writeChildStatus = true)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            UpsertDelegation(conn, tx, task);
            if (writeChildStatus && task.ChildThreadId is { } childId && LoadThreadInternal(conn, tx, childId) is { } child)
            {
                var state = task.State switch
                {
                    DelegatedTaskState.Starting => ThreadStatus.Preparing, DelegatedTaskState.Running => ThreadStatus.Running,
                    DelegatedTaskState.Waiting => ThreadStatus.Waiting, DelegatedTaskState.Completed => ThreadStatus.Completed,
                    DelegatedTaskState.Failed => ThreadStatus.Failed, DelegatedTaskState.Cancelled => ThreadStatus.Cancelled,
                    _ => ThreadStatus.Interrupted
                };
                if (child.Status != state)
                {
                    var updated = child with { Status = state };
                    // Background task status belongs in the thread projection, but it is not a
                    // new conversation action. Leave the durable ordering columns untouched.
                    using var updateStatus = conn.CreateCommand();
                    updateStatus.Transaction = tx;
                    updateStatus.CommandText = "UPDATE threads SET payload_json = $payload WHERE thread_id = $thread;";
                    updateStatus.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ThreadRecord));
                    updateStatus.Parameters.AddWithValue("$thread", childId);
                    updateStatus.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
    }

    private static void UpsertDelegation(SqliteConnection conn, SqliteTransaction tx, DelegatedTaskRecord task)
    {
        var json = JsonSerializer.Serialize(task, DelegationJsonContext.Default.DelegatedTaskRecord);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO delegated_tasks(task_id, parent_id, child_id, payload_json) VALUES($id, $parent, $child, $json)
            ON CONFLICT(task_id) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        cmd.Parameters.AddWithValue("$id", task.TaskId);
        cmd.Parameters.AddWithValue("$parent", task.ParentThreadId);
        cmd.Parameters.AddWithValue("$child", (object?)task.ChildThreadId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$json", json);
        cmd.ExecuteNonQuery();
        AppendEventInternal(conn, tx, task.ParentThreadId, "subagent.updated", json);
    }
}
