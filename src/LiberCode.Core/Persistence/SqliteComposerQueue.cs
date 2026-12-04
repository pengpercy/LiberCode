using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record StoredComposerPrompt(Guid Id, string ThreadId, string Text, ModelSelection Selection,
    RuntimeMode? RuntimeCeiling, InteractionMode? InteractionCeiling, long QueueOrder, bool Claimed = false,
    string? ReplyTurnId = null, ComposerQueueAttachment[]? Attachments = null, bool ReviewCommandOnRestart = false)
{
    public static bool RequiresCommandReview(string text) => text.StartsWith('/') ||
        text.Any(character => char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.CurrencySymbol);
}

public sealed record ComposerQueuePosition(Guid? ComposerId, string? DeliveryId);

[JsonSerializable(typeof(StoredComposerPrompt))]
[JsonSerializable(typeof(ComposerQueueAttachment[]))]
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

    public IReadOnlySet<string> ReadReferencedComposerFiles()
    {
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        // One SQLite snapshot covers every durable owner, including a concurrent queue/draft swap.
        cmd.CommandText = """
            SELECT payload_json, 1 FROM composer_queue
            UNION ALL
            SELECT attachments_json, 0 FROM composer_drafts WHERE attachments_json IS NOT NULL
            UNION ALL
            SELECT attachments_json, 0 FROM project_composer_drafts WHERE attachments_json IS NOT NULL;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var descriptors = reader.GetBoolean(1)
                ? JsonSerializer.Deserialize(reader.GetString(0), ComposerQueueJson.Default.StoredComposerPrompt)?.Attachments
                : JsonSerializer.Deserialize(reader.GetString(0), ComposerQueueJson.Default.ComposerQueueAttachmentArray);
            foreach (var item in descriptors ?? []) referenced.Add(item.Hash);
        }
        return referenced;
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

    public bool TryClaimComposerPromptAndApplyStagedModel(string threadId, Guid id, out ThreadRecord? modelChanged)
    {
        modelChanged = null;
        lock (_sync)
        {
            using var conn = OpenConnection();
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            if (LoadThreadInternal(conn, tx, threadId) is not { } thread) return false;
            using var read = conn.CreateCommand();
            read.Transaction = tx;
            read.CommandText = """
                SELECT q.payload_json, d.base_json, d.pick_json
                FROM composer_queue q LEFT JOIN composer_model_drafts d ON d.thread_id = q.thread_id
                WHERE q.thread_id = $thread AND q.prompt_id = $id AND q.claimed = 0;
                """;
            read.Parameters.AddWithValue("$thread", threadId);
            read.Parameters.AddWithValue("$id", id.ToString("N"));
            ModelSelection? staged = null;
            using (var rows = read.ExecuteReader())
            {
                if (!rows.Read()) return false;
                // Claiming an older queue entry must not overwrite a newer interactive pick.
                if (!rows.IsDBNull(1) && ParseModelSelection(rows.GetString(1)) == thread.Selection &&
                    !rows.IsDBNull(2) && ParseModelSelection(rows.GetString(2)) is { } pick &&
                    JsonSerializer.Deserialize(rows.GetString(0), ComposerQueueJson.Default.StoredComposerPrompt)?.Selection == pick)
                    staged = pick;
            }
            read.CommandText = "UPDATE composer_queue SET claimed = 1 WHERE thread_id = $thread AND prompt_id = $id AND claimed = 0;";
            if (read.ExecuteNonQuery() != 1) return false;
            var updated = staged is null ? null : SetComposerModelInTransaction(conn, tx, thread, staged);
            tx.Commit();
            modelChanged = updated;
            return true;
        }
    }

    public bool RemoveComposerPrompt(string threadId, Guid id) =>
        UpdateComposerQueue("DELETE FROM composer_queue WHERE thread_id = $thread AND prompt_id = $id;", threadId, id);

    public bool ReorderComposerQueue(string threadId, IReadOnlyList<ComposerQueuePosition> order)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE composer_queue SET queue_order = $rank WHERE thread_id = $thread AND prompt_id = $id;";
        cmd.Parameters.AddWithValue("$thread", threadId);
        var rank = cmd.Parameters.Add("$rank", SqliteType.Integer);
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        for (var index = 0; index < order.Count; index++)
        {
            var slot = order[index];
            if (slot.ComposerId is { } composer)
            {
                rank.Value = index;
                id.Value = composer.ToString("N");
                if (cmd.ExecuteNonQuery() != 1) return false;
            }
            else if (slot.DeliveryId is { } deliveryId)
            {
                if (ReadThreadDelivery(conn, tx, deliveryId) is not { Status: ThreadStatus.Queued } receipt ||
                    receipt.ThreadId != threadId) return false;
                WriteThreadDelivery(conn, tx, receipt with { QueueOrder = index });
            }
            else return false;
        }
        tx.Commit();
        return true;
    }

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
            INSERT INTO composer_drafts(thread_id, body, reply_turn_id, attachments_json) VALUES ($thread, $body, $reply, $files)
            ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body, reply_turn_id = excluded.reply_turn_id, attachments_json = excluded.attachments_json;
            """;
        cmd.Parameters.AddWithValue("$body", focused.Text);
        cmd.Parameters.AddWithValue("$reply", (object?)focused.ReplyTurnId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(focused.Attachments));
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
                CASE WHEN $promote THEN COALESCE((
                    SELECT MIN(rank) - 1 FROM (
                        SELECT queue_order AS rank FROM composer_queue WHERE thread_id = $thread
                        UNION ALL
                        SELECT json_extract(payload_json, '$.queueOrder') AS rank FROM thread_deliveries
                        WHERE json_extract(payload_json, '$.threadId') = $thread AND json_extract(payload_json, '$.status') = $queued
                    )
                ), $order) ELSE $order END,
                0, $payload
            FROM threads WHERE thread_id = $thread
            ON CONFLICT(prompt_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$id", prompt.Id.ToString("N"));
        cmd.Parameters.AddWithValue("$thread", prompt.ThreadId);
        cmd.Parameters.AddWithValue("$order", prompt.QueueOrder);
        cmd.Parameters.AddWithValue("$promote", promote);
        cmd.Parameters.AddWithValue("$queued", (int)ThreadStatus.Queued);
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
