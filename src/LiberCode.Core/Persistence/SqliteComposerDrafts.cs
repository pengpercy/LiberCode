namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public string? ReadComposerDraft(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body FROM composer_drafts WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", threadId);
        return cmd.ExecuteScalar() as string;
    }

    public void WriteComposerDraft(string threadId, string body)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$id", threadId);
        if (body.Length == 0)
        {
            cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $id;";
        }
        else
        {
            // Check ownership within the write itself, so a pending save cannot
            // recreate a draft after the conversation or its project was deleted.
            cmd.CommandText = """
                INSERT INTO composer_drafts (thread_id, body)
                SELECT thread_id, $body FROM threads WHERE thread_id = $id
                ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body;
                """;
            cmd.Parameters.AddWithValue("$body", body);
        }
        cmd.ExecuteNonQuery();
    }
}
