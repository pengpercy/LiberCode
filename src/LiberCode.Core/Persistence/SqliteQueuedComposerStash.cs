namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public bool TryMoveEditedComposerPromptToStash(StoredComposerPrompt expected, string editedBody) =>
        TryMoveEditedComposerPromptToStash(expected, editedBody, null);

    /// <summary>Moves an exact unclaimed queue item, retaining only its chosen attachment slots.</summary>
    public bool TryMoveEditedComposerPromptToStash(StoredComposerPrompt expected, string editedBody,
        IReadOnlyList<int>? removedAttachmentIndices)
    {
        if (expected.Claimed || expected.Id == Guid.Empty) return false;
        var originalCount = expected.Attachments?.Length ?? 0;
        var removed = removedAttachmentIndices?.ToArray() ?? [];
        for (var i = 0; i < removed.Length; i++)
            if ((uint)removed[i] >= (uint)originalCount || i > 0 && removed[i] <= removed[i - 1]) return false;
        if (string.IsNullOrWhiteSpace(editedBody) && expected.ReplyTurnId is null &&
            originalCount == removed.Length) return false;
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
        // The editor never supplies new snapshots; keep only selected
        // descriptors from the exact same durable queue row just verified.
        var original = stored.Attachments ?? [];
        var kept = removed.Length == 0 ? original :
            original.Where((_, index) => Array.BinarySearch(removed, index) < 0).ToArray();
        command.Parameters.AddWithValue("$files", SerializeComposerFiles(kept));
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
