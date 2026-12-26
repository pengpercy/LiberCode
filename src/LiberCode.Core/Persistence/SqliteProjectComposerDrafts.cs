namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public IReadOnlyDictionary<string, ProjectDraftSidebarSnapshot> ReadProjectDraftSidebarPreviews(
        IEnumerable<string> visibleProjectIds, string unreadableQuoteLabel)
    {
        var ids = visibleProjectIds.Distinct(StringComparer.Ordinal).ToArray();
        var result = new Dictionary<string, ProjectDraftSidebarSnapshot>(StringComparer.Ordinal);
        if (ids.Length == 0) return result;
        using var conn = OpenConnection();
        foreach (var chunk in ids.Chunk(128))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 1;
            var arguments = string.Join(", ", chunk.Select((id, index) =>
            {
                var key = "$project" + index;
                cmd.Parameters.AddWithValue(key, id);
                return key;
            }));
            // All intermediate text is the original 16,384-character SQL
            // prefix. Only a leading exact marker whose close is not proven
            // inside the old UTF-16 formatting window may request a bounded
            // longer 120,000-character SQL slice of the same row. SQLite
            // substr counts Unicode scalar characters, not UTF-16 units;
            // even a supplementary-only slice transfers at most 240,000
            // UTF-16 units, and Format caps work at 120,000. A UTF-8 byte
            // bound through the close conservatively proves it fits inside
            // the old UTF-16 window without clipping a valid URI.
            cmd.CommandText = $"""
                WITH prefixes AS (
                    SELECT project_id, COALESCE(draft_id, revision) AS draft_id, revision, substr(body, 1, $limit) AS prefix
                    FROM project_composer_drafts WHERE project_id IN ({arguments}) AND
                        (body <> '' OR CASE WHEN json_valid(attachments_json)
                            THEN json_array_length(attachments_json) > 0 ELSE 0 END)
                ), markers AS (
                    SELECT *, instr(substr(prefix, 1, $citationProbe), $citation) AS marker_at FROM prefixes
                ), closes AS (
                    SELECT *, CASE WHEN marker_at > 0 THEN instr(substr(prefix, marker_at), ')') ELSE 0 END AS close_at
                    FROM markers
                )
                SELECT project_id, draft_id, revision,
                    CASE WHEN marker_at > 0 AND (close_at = 0 OR
                            length(CAST(substr(prefix, 1, marker_at + close_at - 1) AS BLOB)) > $limit)
                        THEN (SELECT substr(body, 1, $citationLimit) FROM project_composer_drafts d
                              WHERE d.project_id = closes.project_id AND d.revision = closes.revision)
                        ELSE prefix END
                FROM closes;
                """;
            cmd.Parameters.AddWithValue("$limit", ProjectDraftSidebarPreview.MaximumInput);
            cmd.Parameters.AddWithValue("$citationProbe", ProjectDraftSidebarPreview.CitationProbe);
            cmd.Parameters.AddWithValue("$citation", ProjectDraftSidebarPreview.Citation);
            cmd.Parameters.AddWithValue("$citationLimit", ProjectDraftSidebarPreview.MaximumCitationInput);
            using var rows = cmd.ExecuteReader();
            while (rows.Read())
            {
                var source = rows.GetString(3);
                result.Add(rows.GetString(0), new(rows.GetString(1), rows.GetString(2),
                    ProjectDraftSidebarPreview.Format(source, unreadableQuoteLabel)) { SourceLength = source.Length });
            }
        }
        return result;
    }

    public Dictionary<string, string> ReadProjectComposerDraftLocations()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = """
            SELECT project_id, COALESCE(draft_id, revision)
            FROM project_composer_drafts
            WHERE body <> '' OR CASE WHEN json_valid(attachments_json)
                THEN json_array_length(attachments_json) > 0 ELSE 0 END;
            """;
        using var rows = cmd.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (rows.Read()) result.Add(rows.GetString(0), rows.GetString(1));
        return result;
    }

    public (string Body, string Revision, IReadOnlyList<ComposerQueueAttachment> Attachments)? ReadProjectComposerDraft(string projectId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body, revision, attachments_json FROM project_composer_drafts WHERE project_id = $project;";
        cmd.Parameters.AddWithValue("$project", projectId);
        using var rows = cmd.ExecuteReader();
        return rows.Read() ? (rows.GetString(0), rows.GetString(1),
            ReadSavedComposerDraftAttachments(rows, 2)) : null;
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
            INSERT INTO project_composer_drafts (project_id, body, revision, attachments_json, draft_id)
            SELECT $project, $body, $revision, $files, $revision
            WHERE ($previous IS NULL OR EXISTS (
                SELECT 1 FROM project_composer_drafts WHERE project_id = $project AND revision = $previous
            )) AND (EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
                OR EXISTS (SELECT 1 FROM threads WHERE project_id = $project))
            ON CONFLICT(project_id) DO UPDATE SET body = excluded.body, revision = excluded.revision,
                attachments_json = excluded.attachments_json,
                draft_id = COALESCE(project_composer_drafts.draft_id, project_composer_drafts.revision)
            WHERE project_composer_drafts.revision = $previous;
            """;
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$previous", (object?)previousRevision ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles(attachments));
        return cmd.ExecuteNonQuery() == 1 ? revision : null;
    }

    public string? TryAppendProjectComposerDraftAttachment(string projectId, ComposerQueueAttachment attachment) =>
        AppendProjectComposerDraftAttachment(projectId, attachment, previousRevision: null, guarded: false);

    public string? TryAppendProjectComposerDraftAttachment(string projectId, ComposerQueueAttachment attachment, string? previousRevision) =>
        AppendProjectComposerDraftAttachment(projectId, attachment, previousRevision, guarded: true);

    private string? AppendProjectComposerDraftAttachment(string projectId, ComposerQueueAttachment attachment,
        string? previousRevision, bool guarded)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        // A late import changes the revision, but never replaces the existing body.
        // Compact representation is shared with the usual full-draft write.
        var revision = Guid.NewGuid().ToString("N");
        cmd.CommandText = """
            INSERT INTO project_composer_drafts (project_id, body, revision, attachments_json, draft_id)
            SELECT $project, '', $revision, $files, $revision
            WHERE ($guard = 0 OR $previous IS NULL OR EXISTS (
                SELECT 1 FROM project_composer_drafts WHERE project_id = $project AND revision = $previous
            )) AND (EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
                OR EXISTS (SELECT 1 FROM threads WHERE project_id = $project))
            ON CONFLICT(project_id) DO UPDATE SET revision = excluded.revision,
                draft_id = COALESCE(project_composer_drafts.draft_id, project_composer_drafts.revision),
                attachments_json = json_insert(
                COALESCE(project_composer_drafts.attachments_json, '[]'), '$[#]', json_extract($files, '$[0]'))
            WHERE ($guard = 0 OR project_composer_drafts.revision = $previous) AND NOT EXISTS (
                SELECT 1 FROM json_each(project_composer_drafts.attachments_json)
                WHERE json_extract(value, '$.Hash') = $hash AND json_extract(value, '$.Name') = $name
            );
            """;
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$files", SerializeComposerFiles([attachment]));
        cmd.Parameters.AddWithValue("$previous", (object?)previousRevision ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$guard", guarded);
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
