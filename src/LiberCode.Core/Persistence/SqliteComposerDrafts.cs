namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public string? ReadComposerDraft(string threadId) => ReadComposerDraftState(threadId)?.Body;

    public (string Body, string? ReplyTurnId)? ReadComposerDraftState(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body, reply_turn_id FROM composer_drafts WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", threadId);
        using var rows = cmd.ExecuteReader();
        return rows.Read() ? (rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1)) : null;
    }

    public void WriteComposerDraft(string threadId, string body, string? replyTurnId = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$id", threadId);
        if (body.Length == 0 && replyTurnId is null)
        {
            cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $id;";
        }
        else
        {
            // Check ownership within the write itself, so a pending save cannot
            // recreate a draft after the conversation or its project was deleted.
            cmd.CommandText = """
                INSERT INTO composer_drafts (thread_id, body, reply_turn_id)
                SELECT thread_id, $body, $reply FROM threads WHERE thread_id = $id
                ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body, reply_turn_id = excluded.reply_turn_id;
                """;
            cmd.Parameters.AddWithValue("$body", body);
            cmd.Parameters.AddWithValue("$reply", (object?)replyTurnId ?? DBNull.Value);
        }
        cmd.ExecuteNonQuery();
    }
}
