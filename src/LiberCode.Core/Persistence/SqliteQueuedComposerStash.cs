namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Moves one intact, unclaimed queue item directly to its thread's stash without writing the main draft.</summary>
    public bool TryMoveEditedComposerPromptToStash(StoredComposerPrompt expected, string editedBody)
    {
        if (expected.Claimed || expected.Id == Guid.Empty ||
            (string.IsNullOrWhiteSpace(editedBody) && expected.ReplyTurnId is null &&
             expected.Attachments is not { Length: > 0 })) return false;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT q.payload_json
            FROM composer_queue q JOIN threads t ON t.thread_id = q.thread_id
            WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = 0
                AND NOT EXISTS (SELECT 1 FROM composer_queue_receipts r WHERE r.prompt_id = q.prompt_id);
            """;
        command.Parameters.AddWithValue("$thread", expected.ThreadId);
        command.Parameters.AddWithValue("$id", expected.Id.ToString("N"));
        if (command.ExecuteScalar() is not string payload ||
            DecodeComposerPrompt(payload, expected.ThreadId, expected.Id) is not { } stored ||
            !SameComposerPromptContent(stored, expected) || !ValidStashAttachments(stored.Attachments ?? []))
            return false;

        command.CommandText = """
            INSERT INTO composer_stash(thread_id, body, entry_token, reply_turn_id, attachments_json)
            SELECT $thread, $body, $token, $reply, $files
            WHERE (SELECT count(*) FROM composer_stash WHERE thread_id = $thread) < $limit;
            """;
        command.Parameters.AddWithValue("$body", editedBody);
        command.Parameters.AddWithValue("$token", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$reply", (object?)stored.ReplyTurnId ?? DBNull.Value);
        command.Parameters.AddWithValue("$files", SerializeComposerFiles(stored.Attachments ?? []));
        command.Parameters.AddWithValue("$limit", ComposerStashLimit);
        if (command.ExecuteNonQuery() != 1) return false;

        command.CommandText = """
            DELETE FROM composer_queue
            WHERE thread_id = $thread AND prompt_id = $id AND claimed = 0;
            """;
        if (command.ExecuteNonQuery() != 1) return false;
        transaction.Commit();
        return true;
    }
}
