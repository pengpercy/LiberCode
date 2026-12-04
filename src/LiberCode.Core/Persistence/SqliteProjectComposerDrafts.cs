using System.Text.Json;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public (string Body, string Revision, IReadOnlyList<ComposerQueueAttachment> Attachments)? ReadProjectComposerDraft(string projectId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body, revision, attachments_json FROM project_composer_drafts WHERE project_id = $project;";
        cmd.Parameters.AddWithValue("$project", projectId);
        using var rows = cmd.ExecuteReader();
        return rows.Read() ? (rows.GetString(0), rows.GetString(1),
            rows.IsDBNull(2) ? [] : JsonSerializer.Deserialize(rows.GetString(2), ComposerQueueJson.Default.ComposerQueueAttachmentArray) ?? []) : null;
    }

    public string? WriteProjectComposerDraft(string projectId, string body, string? previousRevision,
        IReadOnlyList<ComposerQueueAttachment>? attachments = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$project", projectId);
        if (body.Length == 0 && attachments is not { Count: > 0 })
        {
            cmd.CommandText = "DELETE FROM project_composer_drafts WHERE project_id = $project AND revision = $previous;";
            cmd.Parameters.AddWithValue("$previous", (object?)previousRevision ?? DBNull.Value);
            cmd.ExecuteNonQuery();
            return null;
        }

        var revision = Guid.NewGuid().ToString("N");
        cmd.CommandText = """
            INSERT INTO project_composer_drafts (project_id, body, revision, attachments_json)
            SELECT $project, $body, $revision, $files
            WHERE EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
                OR EXISTS (SELECT 1 FROM threads WHERE project_id = $project)
            ON CONFLICT(project_id) DO UPDATE SET body = excluded.body, revision = excluded.revision, attachments_json = excluded.attachments_json;
            """;
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(attachments));
        return cmd.ExecuteNonQuery() == 1 ? revision : null;
    }

    public string? TryAppendProjectComposerDraftAttachment(string projectId, ComposerQueueAttachment attachment)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        // A late import changes the revision, but never replaces the existing body.
        // Compact representation is shared with the usual full-draft write.
        var revision = Guid.NewGuid().ToString("N");
        cmd.CommandText = """
            INSERT INTO project_composer_drafts (project_id, body, revision, attachments_json)
            SELECT $project, '', $revision, $files
            WHERE EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
                OR EXISTS (SELECT 1 FROM threads WHERE project_id = $project)
            ON CONFLICT(project_id) DO UPDATE SET revision = excluded.revision, attachments_json = json_insert(
                COALESCE(project_composer_drafts.attachments_json, '[]'), '$[#]', json_extract($files, '$[0]'))
            WHERE NOT EXISTS (
                SELECT 1 FROM json_each(project_composer_drafts.attachments_json)
                WHERE json_extract(value, '$.Hash') = $hash AND json_extract(value, '$.Name') = $name
            );
            """;
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles([attachment]));
        cmd.Parameters.AddWithValue("$hash", attachment.Hash);
        cmd.Parameters.AddWithValue("$name", attachment.Name);
        return cmd.ExecuteNonQuery() == 1 ? revision : null;
    }

    public bool ConsumeProjectComposerDraft(string projectId, string body, string revision,
        IReadOnlyList<ComposerQueueAttachment>? attachments = null)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            DELETE FROM project_composer_drafts WHERE project_id = $id AND body = $body AND revision = $revision
                AND (attachments_json IS $files OR NOT EXISTS (
                    SELECT key, json_extract(value, '$.Hash'), json_extract(value, '$.Name'),
                        json_extract(value, '$.MimeType'), json_extract(value, '$.SizeBytes') FROM json_each(attachments_json)
                    EXCEPT SELECT key, json_extract(value, '$.Hash'), json_extract(value, '$.Name'),
                        json_extract(value, '$.MimeType'), json_extract(value, '$.SizeBytes') FROM json_each($files)
                ) AND COALESCE(json_array_length(attachments_json), 0) = COALESCE(json_array_length($files), 0));
            """;
        cmd.Parameters.AddWithValue("$id", projectId);
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(attachments));
        return cmd.ExecuteNonQuery() == 1;
    }
}
