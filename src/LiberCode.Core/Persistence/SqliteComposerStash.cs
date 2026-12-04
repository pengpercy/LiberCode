namespace LiberCode.Core.Persistence;

public sealed record ThreadComposerStashEntry(long Id, string Token, string Preview, bool IsTruncated);
public sealed record ProjectComposerStashEntry(long Id, string Token, string SourceTitle, string Preview, bool IsTruncated);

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
          AND COALESCE(destination_ui.is_archived, 0) = 0 AND COALESCE(source_ui.is_archived, 0) = 0
          AND CASE WHEN p.value IS NULL THEN 1 WHEN json_valid(p.value) THEN
            COALESCE(json_extract(p.value, '$.remoteHost'), '') = '' AND
            COALESCE(json_extract(p.value, '$.archived'), 0) = 0 ELSE 0 END
        """;

    public bool TryStashComposerDraft(string threadId, string expectedBody)
    {
        if (string.IsNullOrWhiteSpace(expectedBody)) return false;
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$body", expectedBody);
        cmd.Parameters.AddWithValue("$limit", ComposerStashLimit);
        cmd.Parameters.AddWithValue("$token", Guid.NewGuid().ToString("N"));
        cmd.CommandText = """
            INSERT INTO composer_stash(thread_id, body, entry_token)
            SELECT d.thread_id, d.body, $token FROM composer_drafts d INNER JOIN threads t ON t.thread_id = d.thread_id
            WHERE d.thread_id = $thread AND d.body = $body AND d.reply_turn_id IS NULL AND d.attachments_json IS NULL
              AND (SELECT count(*) FROM composer_stash WHERE thread_id = $thread) < $limit;
            """;
        if (cmd.ExecuteNonQuery() != 1) return false;

        cmd.CommandText = "DELETE FROM composer_drafts WHERE thread_id = $thread;";
        if (cmd.ExecuteNonQuery() != 1) return false;
        tx.Commit();
        return true;
    }

    public string? TryRestoreStashedComposerDraft(string threadId) =>
        TryRestoreStashedComposerDraft(threadId, anotherConversationInLocalProject: false);

    public string? TryRestoreLatestProjectComposerStash(string threadId) =>
        TryRestoreStashedComposerDraft(threadId, anotherConversationInLocalProject: true);

    public IReadOnlyList<ThreadComposerStashEntry> ListThreadComposerStash(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$limit", ThreadComposerStashListLimit);
        cmd.CommandText = """
            SELECT s.stash_id, s.entry_token, substr(s.body, 1, 112), length(s.body) > 112
            FROM composer_stash s INNER JOIN threads t ON t.thread_id = s.thread_id
            WHERE s.thread_id = $thread AND s.entry_token <> ''
            ORDER BY s.stash_id DESC LIMIT $limit;
            """;
        using var rows = cmd.ExecuteReader();
        var entries = new List<ThreadComposerStashEntry>();
        while (rows.Read())
            entries.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetBoolean(3)));
        return entries;
    }

    public string? TryRestoreThreadComposerStashEntry(string threadId, long entryId, string entryToken) =>
        entryId > 0 && Guid.TryParseExact(entryToken, "N", out _)
            ? TryRestoreStashedComposerDraft(threadId, anotherConversationInLocalProject: false, entryId, entryToken) : null;

    public IReadOnlyList<ProjectComposerStashEntry> ListProjectComposerStash(string threadId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$limit", ProjectComposerStashListLimit);
        cmd.CommandText = """
            SELECT s.stash_id, s.entry_token, substr(source.title, 1, 72), substr(s.body, 1, 112), length(s.body) > 112
            """ + "\n" + ProjectStashScope + """

              AND s.entry_token <> ''
            ORDER BY s.stash_id DESC LIMIT $limit;
            """;
        using var rows = cmd.ExecuteReader();
        var entries = new List<ProjectComposerStashEntry>();
        while (rows.Read())
            entries.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetBoolean(4)));
        return entries;
    }

    public string? TryRestoreProjectComposerStashEntry(string threadId, long entryId, string entryToken) =>
        entryId > 0 && Guid.TryParseExact(entryToken, "N", out _)
            ? TryRestoreStashedComposerDraft(threadId, anotherConversationInLocalProject: true, entryId, entryToken) : null;

    private string? TryRestoreStashedComposerDraft(string threadId, bool anotherConversationInLocalProject,
        long? entryId = null, string? entryToken = null)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction(deferred: false);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$thread", threadId);
        // Keep the existing same-thread shortcut isolated. The project action is
        // a separate, explicitly requested take from another non-archived thread.
        cmd.CommandText = anotherConversationInLocalProject
            ? "SELECT s.stash_id, s.body\n" + ProjectStashScope + """

                  AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread)
                  AND ($entry IS NULL OR (s.stash_id = $entry AND s.entry_token = $token))
                ORDER BY s.stash_id DESC LIMIT 1;
                """
            : """
                SELECT s.stash_id, s.body FROM composer_stash s INNER JOIN threads t ON t.thread_id = s.thread_id
                WHERE s.thread_id = $thread AND NOT EXISTS (SELECT 1 FROM composer_drafts WHERE thread_id = $thread)
                  AND ($entry IS NULL OR (s.stash_id = $entry AND s.entry_token = $token))
                ORDER BY s.stash_id DESC LIMIT 1;
                """;
        cmd.Parameters.AddWithValue("$entry", (object?)entryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$token", (object?)entryToken ?? DBNull.Value);
        long id;
        string body;
        using (var rows = cmd.ExecuteReader())
        {
            if (!rows.Read()) return null;
            id = rows.GetInt64(0);
            body = rows.GetString(1);
        }

        cmd.Parameters.AddWithValue("$body", body);
        cmd.CommandText = "INSERT INTO composer_drafts(thread_id, body) VALUES($thread, $body);";
        if (cmd.ExecuteNonQuery() != 1) return null;
        cmd.Parameters.AddWithValue("$id", id);
        // The candidate was selected while holding this transaction's write
        // reservation. The unique stash ID is sufficient even for another thread.
        cmd.CommandText = "DELETE FROM composer_stash WHERE stash_id = $id;";
        if (cmd.ExecuteNonQuery() != 1) return null;
        tx.Commit();
        return body;
    }
}
