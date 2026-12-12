using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed record NewThreadDraftPreferences(string Location, string? ProjectHost, ModelSelection? Selection,
    string? ProviderHost, bool? WorkspaceOverride, string? BaseBranch, bool SidebarBranch, string[]? SelectedRepositories = null,
    string? SelectedBaseReference = null)
{
    public bool MatchesProject(string location, string? host) =>
        string.Equals(Location, location, StringComparison.Ordinal) &&
        string.Equals(ProjectHost ?? "", host ?? "", StringComparison.Ordinal);

    public bool MatchesProviderIdentity(ProviderInstanceInfo candidate) =>
        Selection is { } selection && selection.InstanceId == candidate.InstanceId && selection.Driver == candidate.Driver &&
        string.Equals(ProviderHost ?? "", candidate.Configuration?.RemoteHost ?? "", StringComparison.Ordinal);

    public bool MatchesProvider(ProviderInstanceInfo candidate) =>
        MatchesProviderIdentity(candidate) && candidate.Models.Any(model => model.Id == Selection!.ModelId);

    public bool HasChoice => Selection is not null || WorkspaceOverride.HasValue || !string.IsNullOrWhiteSpace(BaseBranch) || SelectedRepositories is not null;

    public static ModelSelection? ChooseCatalogSelection(string instanceId, ModelDescriptor model,
        ModelSelection? projectDefault, ModelSelection? current)
    {
        bool Matches(ModelSelection? candidate) => candidate is not null && candidate.InstanceId == instanceId &&
            candidate.Driver == model.Driver && candidate.ModelId == model.Id;
        // A project default is one coherent choice rather than an effort setting
        // whose remaining options can be borrowed from a different conversation.
        var selected = Matches(projectDefault) ? projectDefault! : Matches(current) ? current! :
            new(instanceId, model.Driver, model.Id, model.DefaultEffort);
        return ValidateSelectionOptions(selected, model);
    }

    public static ModelSelection? ValidateSelectionOptions(ModelSelection selection, ModelDescriptor model) =>
        ComposerModelOptionPolicy.ValidateCatalogSelection(selection, model);

    public static bool IsSafeBaseBranch(string branch) =>
        branch.Length is > 0 and <= 255 && branch != "@" && branch[0] != '-' &&
        !branch.Contains("..", StringComparison.Ordinal) && !branch.Contains("@{", StringComparison.Ordinal) &&
        !branch.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || "~^:?*[\\".Contains(ch)) &&
        branch.Split('/').All(part => part.Length > 0 && part[0] != '.' && part[^1] != '.' &&
            !part.EndsWith(".lock", StringComparison.Ordinal));
}

public sealed record NewThreadDraftState(string Body, string Revision, NewThreadDraftPreferences? Preferences, string DraftId);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(NewThreadDraftPreferences))]
internal sealed partial class NewThreadDraftJsonContext : JsonSerializerContext;

public sealed partial class SqliteOrchestrationEngine
{
    public NewThreadDraftState? ReadNewThreadDraft(string projectId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "SELECT body, revision, preferences_json, COALESCE(draft_id, revision) FROM new_thread_drafts WHERE project_id = $project;";
        cmd.Parameters.AddWithValue("$project", projectId);
        using var rows = cmd.ExecuteReader();
        if (!rows.Read()) return null;
        NewThreadDraftPreferences? preferences = null;
        try
        {
            if (!rows.IsDBNull(2))
                preferences = JsonSerializer.Deserialize(rows.GetString(2), NewThreadDraftJsonContext.Default.NewThreadDraftPreferences);
        }
        catch (JsonException)
        {
            // Invalid metadata must not hide recoverable draft text.
        }
        return new(rows.GetString(0), rows.GetString(1), preferences, rows.GetString(3));
    }

    public string? WriteNewThreadDraft(string projectId, string body, string? previousRevision,
        NewThreadDraftPreferences? preferences = null, string? draftId = null)
    {
        if (body.Length == 0 && preferences?.HasChoice != true)
        {
            if (previousRevision is not null) TryDeleteNewThreadDraft(projectId, previousRevision);
            return null;
        }

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.Parameters.AddWithValue("$project", projectId);
        var revision = Guid.NewGuid().ToString("N");
        cmd.CommandText = """
            INSERT INTO new_thread_drafts (project_id, body, revision, preferences_json, draft_id)
            SELECT $project, $body, $revision, $preferences, $draft
            WHERE (EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project)
                OR EXISTS (SELECT 1 FROM threads WHERE project_id = $project))
              AND ($previous IS NULL OR EXISTS (
                SELECT 1 FROM new_thread_drafts WHERE project_id = $project AND revision = $previous))
            ON CONFLICT(project_id) DO UPDATE SET body = excluded.body, revision = excluded.revision,
                preferences_json = excluded.preferences_json,
                draft_id = COALESCE(new_thread_drafts.draft_id, new_thread_drafts.revision)
            WHERE new_thread_drafts.revision = $previous;
            """;
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$revision", revision);
        cmd.Parameters.AddWithValue("$draft", draftId ?? Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$previous", (object?)previousRevision ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$preferences", preferences?.HasChoice == true
            ? JsonSerializer.Serialize(preferences, NewThreadDraftJsonContext.Default.NewThreadDraftPreferences) : (object)DBNull.Value);
        return cmd.ExecuteNonQuery() == 1 ? revision : null;
    }

    public bool TryDeleteNewThreadDraft(string projectId, string revision)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        cmd.CommandText = "DELETE FROM new_thread_drafts WHERE project_id = $project AND revision = $revision;";
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$revision", revision);
        return cmd.ExecuteNonQuery() == 1;
    }

    /// <summary>Applies reviewed text only, without changing project or draft preferences.</summary>
    public string? TrySeedEmptyNewThreadDraft(string projectId, string location, string draftId, string? expectedRevision, string body)
    {
        if (body.Length == 0) return null;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        var revision = Guid.NewGuid().ToString("N");
        cmd.CommandText = """
            INSERT INTO new_thread_drafts (project_id, body, revision, draft_id)
            SELECT $project, $body, $next, $draft
            WHERE EXISTS (SELECT 1 FROM app_settings WHERE key = 'project.location:' || $project AND value = $location)
              AND NOT EXISTS (
                  SELECT 1 FROM app_settings WHERE key = 'project.settings:' || $project
                    AND CASE WHEN json_valid(value) THEN
                        COALESCE(json_extract(value, '$.archived'),0) <> 0 OR
                        COALESCE(json_extract(value, '$.remoteHost'),'') <> '' ELSE 1 END)
              AND ($expected IS NULL OR EXISTS (
                  SELECT 1 FROM new_thread_drafts WHERE project_id = $project AND revision = $expected))
            ON CONFLICT(project_id) DO UPDATE SET body = excluded.body, revision = excluded.revision,
                draft_id = COALESCE(new_thread_drafts.draft_id, new_thread_drafts.revision)
            WHERE new_thread_drafts.revision = $expected AND new_thread_drafts.body = ''
              AND COALESCE(new_thread_drafts.draft_id, new_thread_drafts.revision) = $draft;
            """;
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$location", location);
        cmd.Parameters.AddWithValue("$draft", draftId);
        cmd.Parameters.AddWithValue("$expected", (object?)expectedRevision ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$next", revision);
        return cmd.ExecuteNonQuery() == 1 ? revision : null;
    }

    public bool TransferNewThreadDraft(string projectId, string threadId, string body, string? revision)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandTimeout = 1;
        cmd.CommandText = body.Length == 0
            ? "SELECT 1 FROM threads WHERE thread_id = $thread AND project_id = $project;"
            : """
                INSERT INTO composer_drafts (thread_id, body)
                SELECT thread_id, $body FROM threads WHERE thread_id = $thread AND project_id = $project
                ON CONFLICT(thread_id) DO NOTHING;
                """;
        cmd.Parameters.AddWithValue("$project", projectId);
        cmd.Parameters.AddWithValue("$thread", threadId);
        cmd.Parameters.AddWithValue("$body", body);
        if (body.Length == 0 ? cmd.ExecuteScalar() is null : cmd.ExecuteNonQuery() != 1) return false;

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
