using System.Text.Json;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // A narrow metadata observation of this exact committed thread/project.
    // No thread payload, filesystem enumeration, provider or project config
    // execution. The displayed root/worktree must still equal the stored row.
    public string? ReadSidebarCommittedWorkspacePath(string threadId, string projectId,
        string expectedRoot, string? expectedWorktree, string? expectedHost)
    {
        if (string.IsNullOrEmpty(threadId) || string.IsNullOrEmpty(projectId) || !SafeLiteral(expectedRoot) ||
            expectedWorktree is not null && !SafeLiteral(expectedWorktree) ||
            !string.IsNullOrEmpty(expectedHost) && expectedWorktree is null) return null;
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT location.value, config.value, state.worktree_path
            FROM threads t
            JOIN app_settings location ON location.key = 'project.location:' || t.project_id
            LEFT JOIN app_settings config ON config.key = 'project.settings:' || t.project_id
            LEFT JOIN thread_ui_state state ON state.thread_id = t.thread_id
            WHERE t.thread_id = $thread AND t.project_id = $project AND COALESCE(state.is_archived, 0) = 0
              AND length(CAST(location.value AS BLOB)) <= 131072
              AND (config.key IS NULL OR length(CAST(config.value AS BLOB)) <= 262144)
              AND (state.worktree_path IS NULL OR length(CAST(state.worktree_path AS BLOB)) <= 131072);
            """;
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetString(0) != expectedRoot ||
            (reader.IsDBNull(2) ? null : reader.GetString(2)) != expectedWorktree) return null;
        // Missing settings are the existing local defaults. An unreadable or
        // differently owned project must not acquire a new local fallback.
        ProjectConfiguration configuration;
        try
        {
            configuration = reader.IsDBNull(1) ? new() :
                JsonSerializer.Deserialize(reader.GetString(1), ProjectConfigurationJson.Default.ProjectConfiguration)
                ?? throw new JsonException();
        }
        catch (JsonException) { return null; }
        if (configuration.Archived ||
            !string.Equals(configuration.RemoteHost ?? "", expectedHost ?? "", StringComparison.Ordinal)) return null;
        return expectedWorktree ?? expectedRoot;

        static bool SafeLiteral(string path) => path.Length is > 0 and <= 32768 &&
            !path.Any(char.IsControl);
    }
}
