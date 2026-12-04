using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public ModelSelection? ReadPendingComposerModel(string threadId, ModelSelection committed)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            SELECT draft.base_json, draft.pick_json, json_extract(threads.payload_json, '$.selection')
            FROM composer_model_drafts AS draft JOIN threads USING (thread_id)
            WHERE thread_id = $thread;
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        using var rows = cmd.ExecuteReader();
        return rows.Read() && ParseModelSelection(rows.GetString(0)) == committed &&
            ParseModelSelection(rows.GetString(2)) == committed ? ParseModelSelection(rows.GetString(1)) : null;
    }

    public bool TryWritePendingComposerModel(string threadId, ModelSelection committed, ModelSelection pending)
    {
        if (string.IsNullOrWhiteSpace(committed.InstanceId) || string.IsNullOrWhiteSpace(pending.InstanceId) ||
            string.IsNullOrWhiteSpace(pending.ModelId) || string.Equals(committed.InstanceId, pending.InstanceId, StringComparison.Ordinal))
            return false;

        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (LoadThreadInternal(conn, tx, threadId)?.Selection != committed) return false;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            INSERT INTO composer_model_drafts (thread_id, base_json, pick_json)
            VALUES ($thread, $base, $pick)
            ON CONFLICT(thread_id) DO UPDATE SET base_json = excluded.base_json, pick_json = excluded.pick_json;
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$base", SerializeModelSelection(committed));
        cmd.Parameters.AddWithValue("$pick", SerializeModelSelection(pending));
        var written = cmd.ExecuteNonQuery() == 1;
        tx.Commit();
        return written;
    }

    public void ClearPendingComposerModel(string threadId, ModelSelection committed)
    {
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (LoadThreadInternal(conn, tx, threadId)?.Selection != committed) return;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = "DELETE FROM composer_model_drafts WHERE thread_id = $thread;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private static string SerializeModelSelection(ModelSelection value) =>
        JsonSerializer.Serialize(value, LiberCodeJsonContext.Default.ModelSelection);

    private static ModelSelection? ParseModelSelection(string value) =>
        JsonSerializer.Deserialize(value, LiberCodeJsonContext.Default.ModelSelection);
}
