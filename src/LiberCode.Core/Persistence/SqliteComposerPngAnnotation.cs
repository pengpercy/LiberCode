using System.Text.Json;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Replaces only an existing, exact draft attachment slot without changing body or reply.</summary>
    public bool TryReplaceComposerPngAttachment(string threadId, ComposerDraftWriteGuard expected,
        int index, ComposerQueueAttachment original, ComposerQueueAttachment replacement)
    {
        if (index is < 0 or >= 100 || expected.AttachmentsJson is not { Length: > 0 and <= 1_000_000 } raw ||
            original.MimeType != "image/png" || replacement.MimeType != original.MimeType ||
            replacement.Name != original.Name || replacement == original ||
            !QueuedFiles.Exists(replacement)) return false;

        try
        {
            using var metadata = JsonDocument.Parse(raw);
            var items = metadata.RootElement;
            if (items.ValueKind != JsonValueKind.Array || index >= items.GetArrayLength() ||
                items[index].Deserialize(ComposerQueueJson.Default.ComposerQueueAttachment) != original)
                return false;
        }
        catch (JsonException) { return false; }

        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (ReadComposerDraftWriteGuard(conn, tx, threadId) != expected) return false;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            UPDATE composer_drafts
            SET attachments_json = json_set(attachments_json, $slot, json_extract($replacement, '$[0]'))
            WHERE thread_id = $thread AND EXISTS (SELECT 1 FROM threads WHERE thread_id = $thread)
            AND NOT EXISTS (SELECT 1 FROM thread_ui_state WHERE thread_id = $thread AND is_archived = 1);
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$slot", "$[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]");
        cmd.Parameters.AddWithValue("$replacement", SerializeComposerFiles([replacement]));
        var changed = cmd.ExecuteNonQuery() == 1;
        tx.Commit();
        return changed;
    }
}
