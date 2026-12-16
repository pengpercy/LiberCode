using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Give already-staged, reviewed source text to one unchanged ordinary draft.</summary>
    public bool TryAppendApprovedConversationAttachment(ThreadRecord expectedSource, string environmentId,
        string targetProjectId, string targetThreadId, ComposerDraftWriteGuard expectedTarget,
        ComposerQueueAttachment attachment)
    {
        if (expectedSource.ThreadId == targetThreadId ||
            expectedSource is not { ImportedConversation: null, LocalSideChatParentId: null, LastActivityAt: { } updatedAt } ||
            expectedSource.Turns.Count is 0 or > 512)
            return false;
        var approved = expectedSource.Turns.Select(turn => new ApprovedConversationTurn(turn.UserMessage, turn.AssistantMarkdown)).ToArray();
        if (ApprovedConversationAttachment.Create(environmentId, expectedSource.ThreadId, expectedSource.Title,
                updatedAt, approved) is not { } generated ||
            attachment != new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(generated.Bytes)),
                generated.FileName, ApprovedConversationAttachment.MimeType, generated.Bytes.Length) ||
            !QueuedFiles.Exists(attachment))
            return false;

        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var transaction = conn.BeginTransaction(deferred: false);
        if (!AvailableThread(expectedSource.ThreadId, expectedSource.ProjectId) ||
            !AvailableThread(targetThreadId, targetProjectId) ||
            LoadThreadInternal(conn, transaction, expectedSource.ThreadId) is not { } source ||
            source.ThreadId != expectedSource.ThreadId || source.ProjectId != expectedSource.ProjectId ||
            source.Title != expectedSource.Title || source.LastActivityAt != updatedAt ||
            source.ImportedConversation is not null || source.LocalSideChatParentId is not null ||
            !source.Turns.Select(turn => (turn.TurnId, turn.UserMessage, turn.AssistantMarkdown, turn.IsInherited))
                .SequenceEqual(expectedSource.Turns.Select(turn => (turn.TurnId, turn.UserMessage, turn.AssistantMarkdown, turn.IsInherited))) ||
            LoadThreadInternal(conn, transaction, targetThreadId) is not { } target ||
            target.ThreadId != targetThreadId || target.ProjectId != targetProjectId ||
            target.ImportedConversation is not null || target.LocalSideChatParentId is not null || target.IsSettled ||
            ReadComposerDraftWriteGuard(conn, transaction, targetThreadId) != expectedTarget ||
            !QueuedFiles.Exists(attachment))
            return false;

        using var command = conn.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        command.CommandText = """
            INSERT INTO composer_drafts (thread_id, body, attachments_json)
            VALUES ($id, '', $files)
            ON CONFLICT(thread_id) DO UPDATE
            SET attachments_json = json_insert(
                COALESCE(composer_drafts.attachments_json, '[]'), '$[#]', json_extract($files, '$[0]'))
            WHERE CASE
                WHEN composer_drafts.attachments_json IS NULL THEN 1
                WHEN NOT json_valid(composer_drafts.attachments_json) THEN 0
                WHEN json_type(composer_drafts.attachments_json) <> 'array' THEN 0
                WHEN json_array_length(composer_drafts.attachments_json) >= 100 THEN 0
                ELSE NOT EXISTS (
                    SELECT 1 FROM json_each(composer_drafts.attachments_json)
                    WHERE CASE WHEN type <> 'object' THEN 1 ELSE
                        COALESCE(json_extract(value, '$.Hash') = $hash AND
                                 json_extract(value, '$.Name') = $name, 1) END)
                END;
            """;
        command.Parameters.AddWithValue("$id", targetThreadId);
        command.Parameters.AddWithValue("$files", SerializeComposerFiles([attachment]));
        command.Parameters.AddWithValue("$hash", attachment.Hash);
        command.Parameters.AddWithValue("$name", attachment.Name);
        if (command.ExecuteNonQuery() != 1) return false;
        transaction.Commit();
        return true;

        bool AvailableThread(string threadId, string projectId)
        {
            using var lookup = conn.CreateCommand();
            lookup.Transaction = transaction;
            lookup.CommandTimeout = 1;
            lookup.CommandText = """
                SELECT 1 FROM threads t
                WHERE t.thread_id = $id AND t.project_id = $project
                    AND NOT EXISTS (SELECT 1 FROM thread_ui_state s
                                    WHERE s.thread_id = t.thread_id AND s.is_archived = 1);
                """;
            lookup.Parameters.AddWithValue("$id", threadId);
            lookup.Parameters.AddWithValue("$project", projectId);
            return lookup.ExecuteScalar() is not null;
        }
    }
}
