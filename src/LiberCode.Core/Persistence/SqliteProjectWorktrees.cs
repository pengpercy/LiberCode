using System.Text.Json;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public void WriteManagedWorktree(string projectId, ManagedProjectWorktree workspace)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO managed_worktrees (workspace_path, project_id, payload_json) VALUES ($path, $project, $json)
            ON CONFLICT(workspace_path) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$path", workspace.ProjectPath);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(workspace, ManagedWorkspaceJson.Default.ManagedProjectWorktree));
        command.ExecuteNonQuery();
    }

    public ManagedProjectWorktree? ReadManagedWorktree(string path)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM managed_worktrees WHERE workspace_path = $path;";
        command.Parameters.AddWithValue("$path", path);
        return ParseManagedWorktree(command.ExecuteScalar() as string);
    }

    public IReadOnlyList<ManagedProjectWorktree> ListManagedWorktrees(string projectId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM managed_worktrees WHERE project_id = $project ORDER BY rowid DESC;";
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var result = new List<ManagedProjectWorktree>();
        while (reader.Read())
            if (ParseManagedWorktree(reader.GetString(0)) is { } workspace)
                result.Add(workspace);
        return result;
    }

    public void ForgetManagedWorktree(string path)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM managed_worktrees WHERE workspace_path = $path;";
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    private static ManagedProjectWorktree? ParseManagedWorktree(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize(json, ManagedWorkspaceJson.Default.ManagedProjectWorktree); }
        catch (JsonException) { return null; }
    }
}
