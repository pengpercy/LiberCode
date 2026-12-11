using System.Text.Json;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed record ThreadComposerStashEntry(long Id, string Token, string Preview, bool IsTruncated)
{
    public bool HasReply { get; init; }
    public bool HasAttachments { get; init; }
}

public sealed record StashedComposerDraft(string Body, string? ReplyTurnId, IReadOnlyList<ComposerQueueAttachment> Attachments);
public sealed record ProjectComposerStashEntry(long Id, string Token, string SourceTitle, string Preview, bool IsTruncated)
{
    public bool HasReply { get; init; }
    public bool HasAttachments { get; init; }
}

/// <summary>One verified stash snapshot, limited to its originating SQLite database and target.</summary>
public sealed class ProjectComposerStashTransfer
{
    internal ProjectComposerStashTransfer(string store, string destination, string project, string source, long id,
        string token, StashedComposerDraft draft, string? filesJson)
    {
        Store = store;
        Destination = destination;
        Project = project;
        Source = source;
        Id = id;
        Token = token;
        Draft = draft;
        FilesJson = filesJson;
    }

    internal string Store { get; }
    internal string Destination { get; }
    internal string Project { get; }
    internal string Source { get; }
    internal long Id { get; }
    internal string Token { get; }
    internal StashedComposerDraft Draft { get; }
    internal string? FilesJson { get; }
    internal IReadOnlyList<(ComposerQueueAttachment Attachment, DateTime Modified, DateTime Created)> CheckedFiles { get; set; } = [];
    public bool DropsSourceReply => Draft.ReplyTurnId is not null;
}

public sealed partial class SqliteOrchestrationEngine
{
    public const int ComposerStashLimit = 32;
    public const int ProjectComposerStashListLimit = 20;
    public const int ThreadComposerStashListLimit = 20;

    private const string ProjectStashScope = """
        FROM threads destination
        JOIN threads source ON source.project_id = destination.project_id AND source.thread_id <> destination.thread_id
        JOIN composer_stash s ON s.thread_id = source.thread_id
        LEFT JOIN thread_ui_state destination_ui ON destination_ui.thread_id = destination.thread_id
        LEFT JOIN thread_ui_state source_ui ON source_ui.thread_id = source.thread_id
        LEFT JOIN app_settings p ON p.key = 'project.settings:' || destination.project_id
        WHERE destination.thread_id = $thread
          AND (($textOnly = 1 AND s.reply_turn_id IS NULL AND s.attachments_json IS NULL)
            OR ($textOnly = 0 AND (s.body <> '' OR s.attachments_json IS NOT NULL)))
          AND COALESCE(destination_ui.is_archived, 0) = 0 AND COALESCE(source_ui.is_archived, 0) = 0
          AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value) THEN
            COALESCE(json_extract(p.value, '$.remoteHost'), '') = '' AND
            COALESCE(json_extract(p.value, '$.archived'), 0) = 0 ELSE 0 END
        """;

    public bool TryStashComposerDraft(string threadId, string expectedBody) =>
        TryStashComposerDraft(threadId, expectedBody, null, []);

    public bool TryStashComposerDraft(string threadId, string expectedBody, string? expectedReplyTurnId,
        IReadOnlyList<ComposerQueueAttachment> expectedAttachments, ComposerDraftWriteGuard? pendingEditGuard = null)
    {
        if (string.IsNullOrWhiteSpace(expectedBody) && expectedReplyTurnId is null && expectedAttachments.Count == 0)
            return false;
        if (!ValidStashAttachments(expectedAttachments))
            return false;
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        // A buffered edit can be stashed immediately only if its committed
        // baseline still matches. The draft update rolls back if the stash is
        // full or failed; no intermediate draft is visible to another instance.
        if (pendingEditGuard is not null &&
            (ReadComposerDraftWriteGuard(conn, tx, threadId) != pendingEditGuard ||
                WriteComposerDraft(conn, tx, threadId, expectedBody, expectedReplyTurnId, expectedAttachments) != 1))
            return false;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$body", expectedBody);
        cmd.Parameters.AddWithValue("$reply", (object?)expectedReplyTurnId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(expectedAttachments));
        cmd.Parameters.AddWithValue("$limit", ComposerStashLimit);
        cmd.Parameters.AddWithValue("$token", Guid.NewGuid().ToString("N"));
        cmd.CommandText = """
            INSERT INTO composer_stash(thread_id, body, entry_token, reply_turn_id, attachments_json)
            SELECT d.thread_id, d.body, $token, d.reply_turn_id, d.attachments_json FROM composer_drafts d INNER JOIN threads t ON t.thread_id = d.thread_id
            WHERE d.thread_id = $thread AND d.body = $body AND d.reply_turn_id IS $reply AND d.attachments_json IS $files
              AND (SELECT count(*) FROM composer_stash WHERE thread_id = $thread) < $limit;
            """;
        if (cmd.ExecuteNonQuery() != 1) return false;

        cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $thread;";
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public string? TryRestoreStashedComposerDraft(string threadId) =>
        TryRestoreStashedComposerDraftCore(threadId, anotherConversationInLocalProject: false, textOnly: true)?.Body;

    public StashedComposerDraft? TryRestoreFullStashedComposerDraft(string threadId) =>
        TryRestoreStashedComposerDraftCore(threadId, anotherConversationInLocalProject: false);

    public string? TryRestoreLatestProjectComposerStash(string threadId) =>
        TryRestoreStashedComposerDraftCore(threadId, anotherConversationInLocalProject: true, textOnly: true)?.Body;

    public IReadOnlyList<ThreadComposerStashEntry> ListThreadComposerStash(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$limit", ThreadComposerStashListLimit);
        cmd.CommandText = """
            SELECT s.stash_id, s.entry_token, substr(s.body, 1, 112), length(s.body) > 112,
                s.reply_turn_id IS NOT NULL, s.attachments_json IS NOT NULL
            FROM composer_stash s INNER JOIN threads t ON t.thread_id = s.thread_id
            WHERE s.thread_id = $thread AND s.entry_token <> ''
            ORDER BY s.stash_id DESC LIMIT $limit;
            """;
        using var rows = cmd.ExecuteReader();
        var entries = new List<ThreadComposerStashEntry>();
        while (rows.Read())
            entries.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetBoolean(3))
            {
                HasReply = rows.GetBoolean(4),
                HasAttachments = rows.GetBoolean(5)
            });
        return entries;
    }

    public bool TryDeleteThreadComposerStashEntry(string threadId, long entryId, string entryToken)
    {
        if (entryId <= 0 || !Guid.TryParseExact(entryToken, "N", out _)) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            DELETE FROM composer_stash
            WHERE thread_id = $thread AND stash_id = $id AND entry_token = $token
              AND EXISTS (SELECT 1 FROM threads t WHERE t.thread_id = $thread AND NOT EXISTS
                (SELECT 1 FROM thread_ui_state u WHERE u.thread_id = $thread AND u.is_archived = 1));
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$id", entryId);
        command.Parameters.AddWithValue("$token", entryToken);
        return command.ExecuteNonQuery() == 1;
    }

    public string? TryRestoreThreadComposerStashEntry(string threadId, long entryId, string entryToken) =>
        entryId > 0 && Guid.TryParseExact(entryToken, "N", out _)
            ? TryRestoreStashedComposerDraftCore(threadId, anotherConversationInLocalProject: false, entryId, entryToken, textOnly: true)?.Body : null;

    public StashedComposerDraft? TryRestoreFullThreadComposerStashEntry(string threadId, long entryId, string entryToken) =>
        entryId > 0 && Guid.TryParseExact(entryToken, "N", out _)
            ? TryRestoreStashedComposerDraftCore(threadId, anotherConversationInLocalProject: false, entryId, entryToken) : null;

    public IReadOnlyList<ProjectComposerStashEntry> ListProjectComposerStash(string threadId, bool includeAttachments = false)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$limit", ProjectComposerStashListLimit);
        cmd.Parameters.AddWithValue("$textOnly", includeAttachments ? 0 : 1);
        cmd.CommandText = """
            SELECT s.stash_id, s.entry_token, substr(source.title, 1, 72), substr(s.body, 1, 112), length(s.body) > 112,
                s.reply_turn_id IS NOT NULL, s.attachments_json IS NOT NULL
            """ + "\n" + ProjectStashScope + """

              AND s.entry_token <> ''
            ORDER BY s.stash_id DESC LIMIT $limit;
            """;
        using var rows = cmd.ExecuteReader();
        var entries = new List<ProjectComposerStashEntry>();
        while (rows.Read())
            entries.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetBoolean(4))
            {
                HasReply = rows.GetBoolean(5),
                HasAttachments = rows.GetBoolean(6)
            });
        return entries;
    }

    public string? TryRestoreProjectComposerStashEntry(string threadId, long entryId, string entryToken) =>
        entryId > 0 && Guid.TryParseExact(entryToken, "N", out _)
            ? TryRestoreStashedComposerDraftCore(threadId, anotherConversationInLocalProject: true, entryId, entryToken, textOnly: true)?.Body : null;

    public async Task<ProjectComposerStashTransfer?> VerifyProjectComposerStashAsync(string threadId,
        long? entryId, string? entryToken, CancellationToken token)
    {
        if (entryId is { } id && (id <= 0 || !Guid.TryParseExact(entryToken, "N", out _))) return null;
        if (entryId is null && entryToken is not null) return null;
        token.ThrowIfCancellationRequested();
        ProjectComposerStashTransfer? transfer = null;
        // Do not reserve a SQLite writer while hashing potentially large files.
        using (var connection = OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandTimeout = 1;
            command.Parameters.AddWithValue("$thread", threadId);
            command.Parameters.AddWithValue("$textOnly", 0);
            command.Parameters.AddWithValue("$entry", (object?)entryId ?? DBNull.Value);
            command.Parameters.AddWithValue("$token", (object?)entryToken ?? DBNull.Value);
            command.CommandText = """
                SELECT s.stash_id, s.entry_token, destination.project_id, source.thread_id, s.body,
                       s.reply_turn_id, s.attachments_json
                """ + "\n" + ProjectStashScope + """

                AND s.entry_token <> ''
                AND ($entry IS NULL OR (s.stash_id = $entry AND s.entry_token = $token))
                AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread)
                ORDER BY s.stash_id DESC LIMIT 1;
                """;
            using var rows = command.ExecuteReader();
            if (!rows.Read() || !Guid.TryParseExact(rows.GetString(1), "N", out _)) return null;
            var body = rows.GetString(4);
            var filesJson = rows.IsDBNull(6) ? null : rows.GetString(6);
            if (!TryReadStashAttachments(filesJson, out var files) || (string.IsNullOrWhiteSpace(body) && files.Length == 0))
                return null;
            transfer = new(_connectionString, threadId, rows.GetString(2), rows.GetString(3), rows.GetInt64(0),
                rows.GetString(1), new(body, rows.IsDBNull(5) ? null : rows.GetString(5), Array.AsReadOnly(files)), filesJson);
        }
        var verified = new List<(ComposerQueueAttachment Attachment, DateTime Modified, DateTime Created)>();
        foreach (var file in transfer.Draft.Attachments.DistinctBy(file => (file.Hash, file.SizeBytes)))
        {
            if (StashFileTimes(file) is not { } before || !await QueuedFiles.VerifyAsync(file, token).ConfigureAwait(false)
                || StashFileTimes(file) != before) return null;
            verified.Add((file, before.Modified, before.Created));
        }
        token.ThrowIfCancellationRequested();
        transfer.CheckedFiles = verified.ToArray();
        return transfer;
    }

    public StashedComposerDraft? TryCommitProjectComposerStash(ProjectComposerStashTransfer transfer)
    {
        ArgumentNullException.ThrowIfNull(transfer);
        if (transfer.Store != _connectionString ||
            transfer.CheckedFiles.Any(file => StashFileTimes(file.Attachment) != (file.Modified, file.Created))) return null;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        command.Parameters.AddWithValue("$thread", transfer.Destination);
        command.Parameters.AddWithValue("$textOnly", 0);
        command.Parameters.AddWithValue("$project", transfer.Project);
        command.Parameters.AddWithValue("$source", transfer.Source);
        command.Parameters.AddWithValue("$id", transfer.Id);
        command.Parameters.AddWithValue("$token", transfer.Token);
        command.Parameters.AddWithValue("$body", transfer.Draft.Body);
        command.Parameters.AddWithValue("$reply", (object?)transfer.Draft.ReplyTurnId ?? DBNull.Value);
        command.Parameters.AddWithValue("$files", (object?)transfer.FilesJson ?? DBNull.Value);
        // Recheck the exact source, scope and an empty live destination in the same
        // transaction that consumes the source. A reply remains scoped to its original thread.
        command.CommandText = """
            INSERT INTO composer_drafts(thread_id, body, reply_turn_id, attachments_json)
            SELECT destination.thread_id, s.body, NULL, s.attachments_json
            """ + "\n" + ProjectStashScope + """

              AND destination.project_id = $project AND source.thread_id = $source
              AND s.stash_id = $id AND s.entry_token = $token AND s.body = $body
              AND s.reply_turn_id IS $reply AND s.attachments_json IS $files
              AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread);
            """;
        if (command.ExecuteNonQuery() != 1) return null;
        command.CommandText = "DELETE FROM composer_stash WHERE stash_id = $id AND thread_id = $source AND entry_token = $token;";
        if (command.ExecuteNonQuery() != 1) return null;
        transaction.Commit();
        return transfer.Draft with { ReplyTurnId = null };
    }

    private StashedComposerDraft? TryRestoreStashedComposerDraftCore(string threadId, bool anotherConversationInLocalProject,
        long? entryId = null, string? entryToken = null, bool textOnly = false)
    {
        using var conn = OpenConnection();
        conn.DefaultTimeout = 1;
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        // Keep the existing same-thread shortcut isolated. The project action is
        // a separate, explicitly requested take from another non-archived thread.
        cmd.CommandText = anotherConversationInLocalProject
            ? "SELECT s.stash_id, s.body, s.reply_turn_id, s.attachments_json\n" + ProjectStashScope + """

                  AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread)
                  AND ($entry IS NULL OR (s.stash_id = $entry AND s.entry_token = $token))
                ORDER BY s.stash_id DESC LIMIT 1;
                """
            : """
                SELECT s.stash_id, s.body, s.reply_turn_id, s.attachments_json FROM composer_stash s INNER JOIN threads t ON t.thread_id = s.thread_id
                WHERE s.thread_id = $thread AND ($textOnly = 0 OR (s.reply_turn_id IS NULL AND s.attachments_json IS NULL))
                  AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread)
                  AND ($entry IS NULL OR NOT EXISTS (
                      SELECT 1 FROM thread_ui_state u WHERE u.thread_id = $thread AND u.is_archived = 1))
                  AND ($entry IS NULL OR (s.stash_id = $entry AND s.entry_token = $token))
                ORDER BY s.stash_id DESC LIMIT 1;
                """;
        cmd.Parameters.AddWithValue("$entry", (object?)entryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$token", (object?)entryToken ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$textOnly", textOnly);
        long id;
        string body;
        string? reply;
        string? filesJson;
        ComposerQueueAttachment[] files;
        using (var rows = cmd.ExecuteReader())
        {
            if (!rows.Read()) return null;
            id = rows.GetInt64(0);
            body = rows.GetString(1);
            reply = rows.IsDBNull(2) ? null : rows.GetString(2);
            filesJson = rows.IsDBNull(3) ? null : rows.GetString(3);
        }
        if (!TryReadStashAttachments(filesJson, out files)) return null;

        // Replies only belong to their original thread. Keep the draft if
        // the referenced turn no longer exists, but never attach a stale reference.
        if (reply is not null &&
            (LoadThreadInternal(conn, tx, threadId) is not { } thread ||
             !ToolStepCitation.TryGetStorageSource(reply, out var sourceTurnId, out var sourceActivityId) ||
             thread.Turns.FirstOrDefault(turn => turn.TurnId == sourceTurnId) is not { } replySource ||
             (sourceActivityId is not null && ToolStepCitation.Create(threadId, replySource, sourceActivityId) is null)))
            reply = null;
        if (body.Length == 0 && files.Length == 0 && reply is null)
            return null;

        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$reply", (object?)reply ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$files", (object?)filesJson ?? DBNull.Value);
        cmd.CommandText = "INSERT INTO composer_drafts(thread_id, body, reply_turn_id, attachments_json) VALUES($thread, $body, $reply, $files);";
        if (cmd.ExecuteNonQuery() != 1) return null;
        cmd.Parameters.AddWithValue("$id", id);
        // The candidate was selected while holding this transaction's write
        // reservation. The unique stash ID is sufficient even for another thread.
        cmd.CommandText = "DELETE FROM composer_stash WHERE stash_id = $id;";
        if (cmd.ExecuteNonQuery() != 1) return null;
        tx.Commit();
        return new(body, reply, files);
    }

    private (DateTime Modified, DateTime Created)? StashFileTimes(ComposerQueueAttachment attachment)
    {
        try
        {
            if (!QueuedFiles.Exists(attachment)) return null;
            var info = new FileInfo(QueuedFiles.PathFor(attachment));
            return (info.LastWriteTimeUtc, info.CreationTimeUtc);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private bool TryReadStashAttachments(string? filesJson, out ComposerQueueAttachment[] files)
    {
        try
        {
            files = filesJson is null ? [] :
                JsonSerializer.Deserialize(filesJson, ComposerQueueJson.Default.ComposerQueueAttachmentArray) ?? [];
            return ValidStashAttachments(files) && (filesJson is null || files.Length != 0);
        }
        catch (JsonException) { files = []; return false; }
    }

    private bool ValidStashAttachments(IReadOnlyList<ComposerQueueAttachment> attachments)
    {
        if (attachments.Count > 100) return false;
        foreach (var attachment in attachments)
        {
            if (attachment is not { Hash: not null, Name.Length: > 0, MimeType.Length: > 0 }) return false;
            try { _ = QueuedFiles.PathFor(attachment); }
            catch (InvalidDataException) { return false; }
        }
        return true;
    }
}
