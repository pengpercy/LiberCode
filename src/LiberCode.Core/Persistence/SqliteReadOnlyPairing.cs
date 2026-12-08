using System.Text.Json;
using LiberCode.Core.Projects;
using LiberCode.Core.Sync;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public string? ReadRegisteredLocalGuestRoute(GuestThreadScope scope)
    {
        if (!ReadOnlyGuestPolicy.IsValidScope(scope) || scope.EnvironmentId != ReadOnlyDevicePairing.LocalEnvironmentId)
            return null;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT location.value, config.value
            FROM threads t
            JOIN app_settings location ON location.key = 'project.location:' || t.project_id
            LEFT JOIN app_settings config ON config.key = 'project.settings:' || t.project_id
            LEFT JOIN thread_ui_state state ON state.thread_id = t.thread_id
            WHERE t.thread_id = $thread AND t.project_id = $project AND COALESCE(state.is_archived, 0) = 0;
            """;
        cmd.Parameters.AddWithValue("$thread", scope.ThreadId);
        cmd.Parameters.AddWithValue("$project", scope.ProjectId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read() || !Path.IsPathFullyQualified(reader.GetString(0))) return null;
        var location = reader.GetString(0);
        if (reader.IsDBNull(1)) return location;
        try
        {
            var project = JsonSerializer.Deserialize(reader.GetString(1), ProjectConfigurationJson.Default.ProjectConfiguration);
            return project is { Archived: false, RemoteHost: null or "" } ? location : null;
        }
        catch (JsonException) { return null; }
    }
}
