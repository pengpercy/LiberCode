using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ComposerDraftWriteGuard(string? Body, string? ReplyTurnId, string? AttachmentsJson);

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
            ReadSavedComposerDraftAttachments(rows, 2)) : null;
    }

    // Preserve the authored draft on a corrupt metadata read. The descriptor
    // has no usable content address; existing integrity validation reports it
    // damaged and rejects its use. Never repair or overwrite the stored bytes here.
    private static readonly ComposerQueueAttachment UnreadableComposerDraftAttachment =
        new("", "attachment", "application/octet-stream", 0);

    private static IReadOnlyList<ComposerQueueAttachment> ReadSavedComposerDraftAttachments(SqliteDataReader row, int column)
    {
        if (row.IsDBNull(column)) return [];
        try
        {
            using var document = JsonDocument.Parse(row.GetString(column));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return [UnreadableComposerDraftAttachment];
            var attachments = new List<ComposerQueueAttachment>();
            var hasUnreadable = false;
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                bool AddReadable()
                {
                    if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("SizeBytes", out var size) ||
                        size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var length) ||
                        length is < 0 or > 50L * 1024 * 1024)
                        return false;
                    try
                    {
                        var file = entry.Deserialize(ComposerQueueJson.Default.ComposerQueueAttachment);
                        if (file is null || string.IsNullOrWhiteSpace(file.Name) || string.IsNullOrWhiteSpace(file.MimeType) ||
                            file.Hash is not { Length: 64 } || !file.Hash.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'))
                            return false;
                        attachments.Add(file);
                        return true;
                    }
                    catch (JsonException) { return false; }
                }
                if (!AddReadable() && !hasUnreadable)
                {
                    attachments.Add(UnreadableComposerDraftAttachment);
                    hasUnreadable = true;
                }
            }
            return attachments;
        }
        catch (JsonException) { return [UnreadableComposerDraftAttachment]; }
    }

    public ComposerDraftWriteGuard ReadComposerDraftWriteGuard(string threadId)
    {
        using var conn = OpenConnection();
        return ReadComposerDraftWriteGuard(conn, null, threadId);
    }

    private static ComposerDraftWriteGuard ReadComposerDraftWriteGuard(SqliteConnection conn, SqliteTransaction? tx, string threadId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body, reply_turn_id, attachments_json FROM composer_drafts WHERE thread_id = $id;";
        cmd.Parameters.AddWithValue("$id", threadId);
        using var row = cmd.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.IsDBNull(1) ? null : row.GetString(1),
            row.IsDBNull(2) ? null : row.GetString(2)) : new(null, null, null);
    }

    /// <summary>Retries only against the stored draft observed before the failed write.</summary>
    public bool TryRetryComposerDraftWrite(string threadId, ComposerDraftWriteGuard expected,
        string body, string? replyTurnId = null, IReadOnlyList<ComposerQueueAttachment>? attachments = null)
    {
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (ReadComposerDraftWriteGuard(conn, tx, threadId) != expected) return false;
        var changed = WriteComposerDraft(conn, tx, threadId, body, replyTurnId, attachments);
        tx.Commit();
        return changed == 1;
    }

    /// <summary>Consumes only the exact nonempty draft of an available local conversation.</summary>
    public bool TryConsumeLocalComposerDraft(string projectId, string threadId, ComposerDraftWriteGuard expected)
    {
        if (expected.Body is not { Length: > 0 } || expected.ReplyTurnId is not null || expected.AttachmentsJson is not null)
            return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (ReadComposerDraftWriteGuard(conn, tx, threadId) != expected) return false;

        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandTimeout = 1;
        command.CommandText = """
            DELETE FROM composer_drafts WHERE thread_id = $thread AND EXISTS (
                SELECT 1 FROM threads t
                LEFT JOIN thread_ui_state u ON u.thread_id = t.thread_id
                LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
                WHERE t.thread_id = $thread AND t.project_id = $project
                  AND COALESCE(u.is_archived, 0) = 0
                  AND CASE WHEN json_valid(t.payload_json)
                      THEN json_extract(t.payload_json, '$.localSideChatParentId') IS NULL ELSE 0 END
                  AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value)
                      THEN COALESCE(json_extract(p.value, '$.archived'), 0) = 0
                        AND COALESCE(json_extract(p.value, '$.remoteHost'), '') = ''
                      ELSE 0 END
            );
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$project", projectId);
        var removed = command.ExecuteNonQuery() == 1;
        tx.Commit();
        return removed;
    }

    /// <summary>Edits only an exact ordinary draft body; preserves stored metadata byte for byte.</summary>
    public bool TryReplaceComposerDraftBody(string threadId, ComposerDraftWriteGuard expected, string body)
    {
        if (body.Length == 0 || body == expected.Body) return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (ReadComposerDraftWriteGuard(conn, tx, threadId) != expected) return false;
        using var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandTimeout = 1;
        command.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            SELECT thread_id, $body FROM threads WHERE thread_id = $thread AND NOT EXISTS (
                SELECT 1 FROM thread_ui_state WHERE thread_id = $thread AND is_archived = 1)
            ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body;
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$body", body);
        var changed = command.ExecuteNonQuery() == 1;
        tx.Commit();
        return changed;
    }

    /// <summary>Checks that a visible ordinary draft snapshot is its exact stored revision.</summary>
    public static bool ComposerDraftWriteGuardMatchesVisible(ComposerDraftWriteGuard guard, string body,
        string? replyTurnId, IReadOnlyList<ComposerQueueAttachment> attachments)
    {
        var storedBody = body.Length != 0 || replyTurnId is not null || attachments.Count != 0 ? body : null;
        return guard == new ComposerDraftWriteGuard(storedBody, replyTurnId, SerializeComposerFiles(attachments) as string);
    }

    /// <summary>Replaces just the exact body of an available owned local main conversation draft.</summary>
    public bool TryReplaceOwnedLocalMainComposerDraftBody(string projectId, string threadId,
        ComposerDraftWriteGuard guard, string body)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(threadId) ||
            body.Length == 0 || body == guard.Body) return false;

        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        if (ReadComposerDraftWriteGuard(conn, tx, threadId) != guard) return false;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            SELECT t.payload_json, p.value FROM threads t
            LEFT JOIN app_settings p ON p.key = 'project.settings:' || t.project_id
            WHERE t.thread_id = $thread AND t.project_id = $project
              AND NOT EXISTS (SELECT 1 FROM thread_ui_state u WHERE u.thread_id = t.thread_id AND u.is_archived != 0)
              AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id);
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$project", projectId);
        using (var row = cmd.ExecuteReader())
        {
            if (!row.Read() || row.IsDBNull(0)) return false;
            try
            {
                if (JsonSerializer.Deserialize(row.GetString(0), LiberCodeJsonContext.Default.ThreadRecord) is not
                    { LocalSideChatParentId: null, ImportedConversation: null, IsBorrowedWorktree: false } thread ||
                    thread.ThreadId != threadId || thread.ProjectId != projectId ||
                    thread.ImportedOmittedMessageCount != 0) return false;
                if (!row.IsDBNull(1) &&
                    (JsonSerializer.Deserialize(row.GetString(1), ProjectConfigurationJson.Default.ProjectConfiguration) is not
                        { Archived: false } project || !string.IsNullOrEmpty(project.RemoteHost))) return false;
            }
            catch (JsonException) { return false; }
        }

        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            SELECT thread_id, $body FROM threads WHERE thread_id = $thread AND project_id = $project
            ON CONFLICT(thread_id) DO UPDATE SET body = excluded.body;
            """;
        cmd.Parameters.AddWithValue("$body", body);
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    /// <summary>Replaces exactly the visible pre-edit snapshot, using the ordinary draft format.</summary>
    public bool TryReplaceComposerDraftBody(string threadId, string original, string? replyTurnId,
        IReadOnlyList<ComposerQueueAttachment> attachments, string body)
    {
        var storedBody = original.Length != 0 || replyTurnId is not null || attachments.Count != 0 ? original : null;
        var expected = new ComposerDraftWriteGuard(storedBody, replyTurnId, SerializeComposerFiles(attachments) as string);
        return TryReplaceComposerDraftBody(threadId, expected, body);
    }

    public void WriteComposerDraft(string threadId, string body, string? replyTurnId = null, IReadOnlyList<ComposerQueueAttachment>? attachments = null)
    {
        using var conn = OpenConnection();
        WriteComposerDraft(conn, null, threadId, body, replyTurnId, attachments);
    }

    private static int WriteComposerDraft(SqliteConnection conn, SqliteTransaction? tx, string threadId,
        string body, string? replyTurnId, IReadOnlyList<ComposerQueueAttachment>? attachments)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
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
        return cmd.ExecuteNonQuery();
    }

    public bool TryImportEmptyComposerDraft(string projectId, string threadId, string body,
        IReadOnlyList<ComposerQueueAttachment> files)
    {
        if (body.Length == 0 && files.Count == 0) return false;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body, attachments_json)
            SELECT thread_id, $body, $files FROM threads WHERE thread_id = $thread AND project_id = $project
            ON CONFLICT(thread_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(files));
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool TryAppendComposerDraftAttachment(string threadId, ComposerQueueAttachment attachment)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        // A completed import into a background conversation must not overwrite
        // text or reply changes written while the file was being copied.
        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body, attachments_json)
            SELECT thread_id, '', $files FROM threads WHERE thread_id = $id
            ON CONFLICT(thread_id) DO UPDATE
            SET attachments_json = json_insert(
                COALESCE(composer_drafts.attachments_json, '[]'), '$[#]', json_extract($files, '$[0]'))
            WHERE NOT EXISTS (
                SELECT 1 FROM json_each(composer_drafts.attachments_json)
                WHERE json_extract(value, '$.Hash') = $hash AND json_extract(value, '$.Name') = $name
            );
            """;
        cmd.Parameters.AddWithValue("$id", threadId);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles([attachment]));
        cmd.Parameters.AddWithValue("$hash", attachment.Hash);
        cmd.Parameters.AddWithValue("$name", attachment.Name);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool TryInsertRecalledComposerText(string threadId, string body) => TryInsertEmptyComposerDraftText(threadId, body);

    private bool TryInsertEmptyComposerDraftText(string threadId, string body)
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
