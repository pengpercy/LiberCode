using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed record ProjectComposerDraftIdentity(string DraftId, ModelSelection? Model);

public sealed partial class SqliteOrchestrationEngine
{
    public ProjectComposerDraftIdentity? ReadProjectComposerDraftIdentity(string projectId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = "SELECT COALESCE(draft_id, revision), model_json FROM project_composer_drafts WHERE project_id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        using var rows = command.ExecuteReader();
        if (!rows.Read()) return null;
        ModelSelection? model = null;
        try { if (!rows.IsDBNull(1)) model = ParseModelSelection(rows.GetString(1)); }
        catch (JsonException) { }
        return new(rows.GetString(0), model);
    }

    public bool IsProjectComposerDraftOccupied(string projectId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = "SELECT 1 FROM project_composer_drafts WHERE project_id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Changes the mapping of one exact draft, never copying it or replacing a destination draft.</summary>
    public bool MoveProjectComposerDraft(string source, string sourceLocation, string destination, string destinationLocation,
        string expectedDraftId, string expectedRevision, ModelSelection model)
    {
        if (source == destination || sourceLocation == destinationLocation) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        var clearWorkspace = HasProjectComposerWorkspaceChoiceColumn(command) ? ", workspace_choice_json = NULL" : "";
        command.CommandText = $$"""
            UPDATE project_composer_drafts SET project_id = $destination, revision = $next,
                draft_id = COALESCE(draft_id, revision), model_json = $model{{clearWorkspace}}
            WHERE project_id = $source AND revision = $expected AND COALESCE(draft_id, revision) = $draft
              AND (body <> '' OR attachments_json IS NOT NULL)
              AND NOT EXISTS (SELECT 1 FROM project_composer_drafts WHERE project_id = $destination)
              AND NOT EXISTS (
                  SELECT 1 FROM app_settings WHERE key IN ('project.settings:' || $source, 'project.settings:' || $destination)
                    AND CASE WHEN json_valid(value) THEN
                        COALESCE(json_extract(value, '$.archived'),0) <> 0 OR
                        COALESCE(json_extract(value, '$.remoteHost'),'') <> '' ELSE 1 END
              )
              AND EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $source AND value = $sourceLocation)
              AND EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $destination AND value = $destinationLocation);
            """;
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$sourceLocation", sourceLocation);
        command.Parameters.AddWithValue("$destination", destination);
        command.Parameters.AddWithValue("$destinationLocation", destinationLocation);
        command.Parameters.AddWithValue("$draft", expectedDraftId);
        command.Parameters.AddWithValue("$expected", expectedRevision);
        command.Parameters.AddWithValue("$model", SerializeModelSelection(model));
        command.Parameters.AddWithValue("$next", Guid.NewGuid().ToString("N"));
        return command.ExecuteNonQuery() == 1;
    }
}
