using System.Text.Json;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // A picker snapshot can outlive an archive, project move, or another
    // window binding a second conversation. Never create or repair an owner.
    public bool ConfirmsWorktreeThreadRoute(string project, string location, string sourceId,
        string sourceDirectory, string? sourceBranch, string targetId, string path, string branch)
    {
        if (sourceId == targetId || !Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(location))
            return false;
        using var db = OpenConnection();
        db.DefaultTimeout = 1;
        using var snapshot = db.BeginTransaction(deferred: true);
        using var read = db.CreateCommand();
        read.Transaction = snapshot;
        read.CommandText = """
            SELECT config.value FROM app_settings root
            LEFT JOIN app_settings config ON config.key = 'project.settings:' || $project
            WHERE root.key = 'project.location:' || $project AND root.value = $location;
            """;
        read.Parameters.AddWithValue("$project", project);
        read.Parameters.AddWithValue("$location", location);
        using (var projectRow = read.ExecuteReader())
        {
            if (!projectRow.Read()) return false;
            if (!projectRow.IsDBNull(0) && JsonSerializer.Deserialize(projectRow.GetString(0),
                ProjectConfigurationJson.Default.ProjectConfiguration) is not { Archived: false, RemoteHost: null or "" })
                return false;
        }

        read.CommandText = """
            SELECT t.thread_id, s.worktree_path, s.branch,
                   t.project_id = $project AND COALESCE(s.is_archived, 0) = 0
                   AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id)
            FROM threads t LEFT JOIN thread_ui_state s ON t.thread_id = s.thread_id
            WHERE t.thread_id = $source OR s.worktree_path IS NOT NULL
            LIMIT 4097;
            """;
        read.Parameters.Clear();
        read.Parameters.AddWithValue("$project", project);
        read.Parameters.AddWithValue("$source", sourceId);
        using var rows = read.ExecuteReader();
        var count = 0;
        var source = false;
        var target = false;
        while (rows.Read())
        {
            if (++count > 4096) return false;
            var id = rows.GetString(0);
            var directory = rows.IsDBNull(1) ? location : rows.GetString(1);
            if (id == sourceId)
                source = rows.GetBoolean(3) && directory == sourceDirectory &&
                    (rows.IsDBNull(1) || !rows.IsDBNull(2) && rows.GetString(2) == sourceBranch);
            if (!Path.IsPathFullyQualified(directory) || !ProjectMachine.Local.SamePath(directory, path)) continue;
            if (target || id != targetId || !rows.GetBoolean(3) || rows.IsDBNull(1) || directory != path ||
                rows.IsDBNull(2) || rows.GetString(2) != branch) return false;
            target = true;
        }
        return source && target;
    }
}
