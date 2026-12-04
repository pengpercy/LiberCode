namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public (string Body, string Revision)? ReadNewThreadDraft(string projectId) =>
        ReadProjectTextDraft(projectId, composer: false);

    public (string Body, string Revision)? ReadProjectComposerDraft(string projectId) =>
        ReadProjectTextDraft(projectId, composer: true);

    private (string Body, string Revision)? ReadProjectTextDraft(string projectId, bool composer)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        var table = composer ? "project_composer_drafts" : "new_thread_drafts";
        cmd.CommandText = $"SELECT body, revision FROM {table} WHERE project_id = $project;";
        cmd.Parameters.AddWithValue("$project", projectId);
        using var rows = cmd.ExecuteReader();
        return rows.Read() ? (rows.GetString(0), rows.GetString(1)) : null;
    }

    public string? WriteNewThreadDraft(string projectId, string body, string? previousRevision) =>
        WriteProjectTextDraft(projectId, body, previousRevision, composer: false);

    public string? WriteProjectComposerDraft(string projectId, string body, string? previousRevision) =>
        WriteProjectTextDraft(projectId, body, previousRevision, composer: true);

    private string? WriteProjectTextDraft(string projectId, string body, string? previousRevision, bool composer)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$project", projectId);
        var table = composer ? "project_composer_drafts" : "new_thread_drafts";
        if (body.Length == 0)
        {
            cmd.CommandText = $"DELETE FROM {table} WHERE project_id = $project AND revision = $previous;";
            cmd.Parameters.AddWithValue("$previous", (object?)previousRevision ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            return null;
        }

        // Check the project registration in the same statement as the write,
        // even if the edited text was captured before the project was removed.
        var revision = Guid.NewGuid().ToString("N");
        cmd.CommandText = $"""
            INSERT INTO {table} (project_id, body, revision)
            SELECT $project, $body, $revision
            WHERE EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
                OR EXISTS (SELECT 1 FROM threads WHERE project_id = $project)
            ON CONFLICT(project_id) DO UPDATE SET body = excluded.body, revision = excluded.revision;
            """;
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$revision", revision);
        return cmd.ExecuteNonQuery() == 1 ? revision : null;
    }

    public bool ConsumeProjectComposerDraft(string projectId, string body, string revision)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "DELETE FROM project_composer_drafts WHERE project_id = $id AND body = $body AND revision = $revision;";
        cmd.Parameters.AddWithValue("$id", projectId);
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$revision", revision);
        return cmd.ExecuteNonQuery() == 1;
    }

    public bool TransferNewThreadDraft(string projectId, string threadId, string body, string? revision)
    {
        if (body.Length == 0) return true;

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            SELECT thread_id, $body FROM threads WHERE thread_id = $thread AND project_id = $project
            ON CONFLICT(thread_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$body", body);
        if (cmd.ExecuteNonQuery() != 1) return false;

        // A different writer or later edit can have saved a new revision while
        // worktree setup was underway. Keep that draft for the next conversation.
        if (revision is not null)
        {
            cmd.CommandText = "DELETE FROM new_thread_drafts WHERE project_id = $project AND revision = $revision AND body = $body;";
            cmd.Parameters.AddWithValue("$revision", revision);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return true;
    }
}
