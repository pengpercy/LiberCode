using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    internal IReadOnlyList<DelegatedTaskRecord> ReadDelegatedTasks()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload_json FROM delegated_tasks;";
        using var reader = cmd.ExecuteReader();
        var rows = new List<DelegatedTaskRecord>();
        while (reader.Read())
            if (JsonSerializer.Deserialize(reader.GetString(0), DelegationJsonContext.Default.DelegatedTaskRecord) is { } row)
                rows.Add(row);
        return rows;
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
