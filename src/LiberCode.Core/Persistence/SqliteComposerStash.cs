namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public const int ComposerStashLimit = 32;

    public bool TryStashComposerDraft(string threadId, string expectedBody)
    {
        if (string.IsNullOrWhiteSpace(expectedBody)) return false;
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$body", expectedBody);
        cmd.Parameters.AddWithValue("$limit", ComposerStashLimit);
        cmd.CommandText = """
            INSERT INTO composer_stash(thread_id, body)
            SELECT d.thread_id, d.body FROM composer_drafts d INNER JOIN threads t ON t.thread_id = d.thread_id
            WHERE d.thread_id = $thread AND d.body = $body AND d.reply_turn_id IS NULL AND d.attachments_json IS NULL
              AND (SELECT count(*) FROM composer_stash WHERE thread_id = $thread) < $limit;
            """;
        if (cmd.ExecuteNonQuery() != 1) return false;

        cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $thread;";
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public string? TryRestoreStashedComposerDraft(string threadId)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.CommandText = """
            SELECT s.stash_id, s.body FROM composer_stash s INNER JOIN threads t ON t.thread_id = s.thread_id
            WHERE s.thread_id = $thread AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread)
            ORDER BY s.stash_id DESC LIMIT 1;
            """;
        long id;
        string body;
        using (var rows = cmd.ExecuteReader())
        {
            if (!rows.Read()) return null;
            id = rows.GetInt64(0);
            body = rows.GetString(1);
        }

        cmd.Parameters.AddWithValue("$body", body);
        cmd.CommandText = "INSERT INTO composer_drafts(thread_id, body) VALUES($thread, $body);";
        if (cmd.ExecuteNonQuery() != 1) return null;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.CommandText = "DELETE FROM composer_stash WHERE thread_id = $thread AND stash_id = $id;";
        if (cmd.ExecuteNonQuery() != 1) return null;
        tx.Commit();
        return body;
    }
}
