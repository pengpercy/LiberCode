using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record StoredComposerPrompt(Guid Id, string ThreadId, string Text, ModelSelection Selection,
    RuntimeMode? RuntimeCeiling, InteractionMode? InteractionCeiling, long QueueOrder, bool Claimed = false)
{
    public static bool SupportsPersistence(string text, bool hasFiles, bool hasReply) =>
        !hasFiles && !hasReply && !string.IsNullOrWhiteSpace(text) &&
        !text.StartsWith('/') && !text.Any(character => char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.CurrencySymbol);
}

[JsonSerializable(typeof(StoredComposerPrompt))]
internal partial class ComposerQueueJson : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    public IReadOnlyList<StoredComposerPrompt> ReadComposerQueue()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT q.payload_json, q.queue_order, q.claimed
            FROM composer_queue q INNER JOIN threads t ON t.thread_id = q.thread_id
            ORDER BY q.queue_order, q.prompt_id;
            """;
        using var reader = cmd.ExecuteReader();
        var queue = new List<StoredComposerPrompt>();
        while (reader.Read())
            if (JsonSerializer.Deserialize(reader.GetString(0), ComposerQueueJson.Default.StoredComposerPrompt) is { } row)
                queue.Add(row with { QueueOrder = reader.GetInt64(1), Claimed = reader.GetBoolean(2) });
        return queue;
    }

    public bool TryQueueComposerPrompt(StoredComposerPrompt prompt, bool promote)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        if (!InsertComposerPrompt(conn, tx, prompt, promote))
            return false;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", prompt.ThreadId);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public bool TryClaimComposerPrompt(string threadId, Guid id) =>
        UpdateComposerQueue("UPDATE composer_queue SET claimed = 1 WHERE thread_id = $thread AND prompt_id = $id AND claimed = 0;", threadId, id);

    public bool RemoveComposerPrompt(string threadId, Guid id) =>
        UpdateComposerQueue("DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;", threadId, id);

    public bool SwapComposerPromptOrder(string threadId, Guid first, Guid second)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT queue_order FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        var id = cmd.Parameters.AddWithValue("$id", first.ToString("N"));
        var from = cmd.ExecuteScalar();
        id.Value = second.ToString("N");
        var to = cmd.ExecuteScalar();
        if (from is not long || to is not long) return false;
        cmd.CommandText = """
            UPDATE composer_queue SET queue_order = CASE prompt_id WHEN $first THEN $to ELSE $from END
            WHERE thread_id = $thread AND prompt_id IN ($first, $id);
            """;
        cmd.Parameters.AddWithValue("$first", first.ToString("N"));
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    public bool MoveComposerPromptToDraft(StoredComposerPrompt focused, StoredComposerPrompt? replacement)
    {
        if (replacement is not null && replacement.ThreadId != focused.ThreadId)
            throw new ArgumentException("Replacement must belong to the same conversation.", nameof(replacement));
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT queue_order FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id AND claimed = $claimed;";
        cmd.Parameters.AddWithValue("$thread", focused.ThreadId);
        cmd.Parameters.AddWithValue("$id", focused.Id.ToString("N"));
        cmd.Parameters.AddWithValue("$claimed", focused.Claimed);
        if (cmd.ExecuteScalar() is not long order) return false;
        cmd.CommandText = "DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;";
        cmd.ExecuteNonQuery();
        if (replacement is not null && !InsertComposerPrompt(conn, tx, replacement with { QueueOrder = order }, promote: false))
            return false;

        cmd.CommandText = """
            INSERT INTO composer_drafts(thread_id, body, reply_turn_id) VALUES ($thread, $body, NULL)
            ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body, reply_turn_id = NULL;
            """;
        cmd.Parameters.AddWithValue("$body", focused.Text);
        cmd.ExecuteNonQuery();
        tx.Commit();
        return true;
    }

    private bool UpdateComposerQueue(string statement, string threadId, Guid id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = statement;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$id", id.ToString("N"));
        return cmd.ExecuteNonQuery() == 1;
    }

    private static bool InsertComposerPrompt(SqliteConnection conn, SqliteTransaction tx, StoredComposerPrompt prompt, bool promote)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO composer_queue(prompt_id, thread_id, queue_order, claimed, payload_json)
            SELECT $id, thread_id,
                CASE WHEN $promote THEN COALESCE((SELECT MIN(queue_order) - 1 FROM composer_queue WHERE thread_id = $thread), $order)
                     ELSE $order END,
                0, $payload
            FROM threads WHERE thread_id = $thread
            ON CONFLICT(prompt_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$id", prompt.Id.ToString("N"));
        cmd.Parameters.AddWithValue("$thread", prompt.ThreadId);
        cmd.Parameters.AddWithValue("$order", prompt.QueueOrder);
        cmd.Parameters.AddWithValue("$promote", promote);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(prompt, ComposerQueueJson.Default.StoredComposerPrompt));
        return cmd.ExecuteNonQuery() == 1;
    }

    private static void SettleComposerQueueWithTurn(SqliteConnection conn, SqliteTransaction tx, string threadId, Guid? id)
    {
        if (id is null) return;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id AND claimed = 1;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$id", id.Value.ToString("N"));
        cmd.ExecuteNonQuery();
    }
}
