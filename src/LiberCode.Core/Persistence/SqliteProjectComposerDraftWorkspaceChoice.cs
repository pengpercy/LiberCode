using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ProjectComposerWorkspaceChoice(string Location, bool? WorktreeOverride, string? BranchLabel, string? CanonicalRef);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ProjectComposerWorkspaceChoice))]
internal sealed partial class ProjectComposerWorkspaceChoiceJsonContext : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    private const string WorkspaceChoiceOwner = """
        WHERE project_id = $project AND revision = $expected AND COALESCE(draft_id, revision) = $draft
          AND body <> ''
          AND EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project AND value = $location)
          AND NOT EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.settings:' || $project
            AND CASE WHEN json_valid(value) THEN json_type(value) <> 'object' OR
              COALESCE(json_extract(value, '$.archived'),0) <> 0 OR
              COALESCE(json_extract(value, '$.remoteHost'),'') <> '' ELSE 1 END)
        """;

    public bool TryReadProjectComposerDraftWorkspaceChoice(string projectId, string draftId, string expectedRevision,
        string location, out ProjectComposerWorkspaceChoice? choice)
    {
        choice = null;
        if (!ValidWorkspaceChoiceAnchor(projectId, draftId, expectedRevision, location)) return false;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        if (!HasProjectComposerWorkspaceChoiceColumn(command)) return false;
        BindWorkspaceChoiceOwner(command, projectId, draftId, expectedRevision, location);
        command.CommandText = "SELECT workspace_choice_json FROM project_composer_drafts " + WorkspaceChoiceOwner;
        using var row = command.ExecuteReader();
        if (!row.Read()) return false;
        if (row.IsDBNull(0)) return true;
        if (row.GetValue(0) is not string { Length: > 0 and <= 16384 } json) return false;
        try
        {
            var parsed = JsonSerializer.Deserialize(json, ProjectComposerWorkspaceChoiceJsonContext.Default.ProjectComposerWorkspaceChoice);
            if (parsed is null || !ValidWorkspaceChoice(parsed, location)) return false;
            choice = parsed;
            return true;
        }
        catch (JsonException) { return false; }
    }

    public string? TryUpdateProjectComposerDraftWorkspaceChoice(string projectId, string draftId, string expectedRevision,
        string location, ProjectComposerWorkspaceChoice? choice)
    {
        if (!ValidWorkspaceChoiceAnchor(projectId, draftId, expectedRevision, location) ||
            choice is not null && !ValidWorkspaceChoice(choice, location)) return null;
        var json = choice is null ? null : JsonSerializer.Serialize(choice,
            ProjectComposerWorkspaceChoiceJsonContext.Default.ProjectComposerWorkspaceChoice);
        if (json is { Length: > 16384 }) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        if (!HasProjectComposerWorkspaceChoiceColumn(command)) return null;
        BindWorkspaceChoiceOwner(command, projectId, draftId, expectedRevision, location);
        var next = Guid.NewGuid().ToString("N");
        command.CommandText = "UPDATE project_composer_drafts SET workspace_choice_json = $choice, revision = $next, " +
            "draft_id = COALESCE(draft_id, revision) " + WorkspaceChoiceOwner;
        command.Parameters.AddWithValue("$choice", (object?)json ?? DBNull.Value);
        command.Parameters.AddWithValue("$next", next);
        return command.ExecuteNonQuery() == 1 ? next : null;
    }

    private static bool ValidWorkspaceChoiceAnchor(string projectId, string draftId, string revision, string location) =>
        !string.IsNullOrEmpty(projectId) && !string.IsNullOrEmpty(draftId) && !string.IsNullOrEmpty(revision) &&
        !string.IsNullOrEmpty(location) && location.Length <= 4096 && Path.IsPathFullyQualified(location) &&
        !location.Any(char.IsControl);

    private static bool ValidWorkspaceChoice(ProjectComposerWorkspaceChoice choice, string location) =>
        string.Equals(choice.Location, location, StringComparison.Ordinal) &&
        (choice.BranchLabel is null && choice.CanonicalRef is null ? choice.WorktreeOverride.HasValue :
            choice.WorktreeOverride != false && choice.BranchLabel is { } label && choice.CanonicalRef is { } fullRef &&
            NewThreadDraftPreferences.IsSafeBaseBranch(label) && NewThreadDraftPreferences.IsSafeBaseBranch(fullRef) &&
            string.Equals(fullRef, "refs/heads/" + label, StringComparison.Ordinal));

    private static bool HasProjectComposerWorkspaceChoiceColumn(SqliteCommand command)
    {
        command.CommandText = "SELECT 1 FROM pragma_table_info('project_composer_drafts') WHERE name = 'workspace_choice_json';";
        return command.ExecuteScalar() is not null;
    }

    private static void BindWorkspaceChoiceOwner(SqliteCommand command, string projectId, string draftId,
        string expectedRevision, string location)
    {
        command.CommandTimeout = 1;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$draft", draftId);
        command.Parameters.AddWithValue("$expected", expectedRevision);
        command.Parameters.AddWithValue("$location", location);
    }
}
