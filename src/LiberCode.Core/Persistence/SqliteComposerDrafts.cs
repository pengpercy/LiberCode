using System.Text.Json;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public string? ReadComposerDraft(string threadId) => ReadComposerDraftState(threadId)?.Body;

    public (string Body, string? ReplyTurnId)? ReadComposerDraftState(string threadId) =>
        ReadFullComposerDraftState(threadId) is { } saved ? (saved.Body, saved.ReplyTurnId) : null;

    public (string Body, string? ReplyTurnId, IReadOnlyList<ComposerQueueAttachment> Attachments)? ReadFullComposerDraftState(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body, reply_turn_id, attachments_json FROM composer_drafts WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", threadId);
        using var rows = cmd.ExecuteReader();
        return rows.Read() ? (rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1),
            rows.IsDBNull(2) ? [] : JsonSerializer.Deserialize(rows.GetString(2), ComposerQueueJson.Default.ComposerQueueAttachmentArray) ?? []) : null;
    }

    public void WriteComposerDraft(string threadId, string body, string? replyTurnId = null, IReadOnlyList<ComposerQueueAttachment>? attachments = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$id", threadId);
        if (body.Length == 0 && replyTurnId is null && attachments is not { Count: > 0 })
        {
            cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $id;";
        }
        else
        {
            // Check ownership within the write itself, so a pending save cannot
            // recreate a draft after the conversation or its project was deleted.
            cmd.CommandText = """
                INSERT INTO composer_drafts (thread_id, body, reply_turn_id, attachments_json)
                SELECT thread_id, $body, $reply, $files FROM threads WHERE thread_id = $id
                ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body, reply_turn_id = excluded.reply_turn_id, attachments_json = excluded.attachments_json;
                """;
            cmd.Parameters.AddWithValue("$body", body);
            cmd.Parameters.AddWithValue("$reply", (object?)replyTurnId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(attachments));
        }
        cmd.ExecuteNonQuery();
    }
    public bool TryInsertRecalledComposerText(string threadId, string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return false;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            SELECT thread_id, $body FROM threads WHERE thread_id = $id
            ON CONFLICT(thread_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$id", threadId);
        cmd.Parameters.AddWithValue("$body", body);
        return cmd.ExecuteNonQuery() == 1;
    }

    private static object SerializeComposerFiles(IReadOnlyList<ComposerQueueAttachment>? attachments) =>
        attachments is { Count: > 0 }
            ? JsonSerializer.Serialize(attachments.ToArray(), ComposerQueueJson.Default.ComposerQueueAttachmentArray)
            : DBNull.Value;
}
