using System.Text.Json;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ManagedWorktreeDeletionAdvisory(string RegisteredPath, int OtherKnownConversations);

public sealed partial class SqliteOrchestrationEngine
{
    // A bounded, read-only advisory about retained records, not a Git
    // worktree identity proof, cleanup eligibility decision or deletion permit.
    public ManagedWorktreeDeletionAdvisory? ReadManagedWorktreeDeletionAdvisory(
        string threadId, string projectId, string projectLocation, string expectedWorktree)
    {
        try
        {
            var registered = OrdinarySpelling(expectedWorktree);
            var projectRoot = OrdinarySpelling(projectLocation);
            if (registered is null || projectRoot is null || PathsEqual(registered, projectRoot)) return null;
            using var db = OpenConnection();
            using var read = db.BeginTransaction(deferred: true);

            // Confirm that the live persisted project still names this local
            // root; a changed/invalid remote setting is not a local advisory.
            using (var setting = db.CreateCommand())
            {
                setting.Transaction = read;
                setting.CommandText = "SELECT value FROM app_settings WHERE key = $key;";
                setting.Parameters.AddWithValue("$key", "project.location:" + projectId);
                if (setting.ExecuteScalar() is not string location ||
                    OrdinarySpelling(location) is not { } savedRoot || !PathsEqual(savedRoot, projectRoot)) return null;
                setting.Parameters["$key"].Value = ProjectConfiguration.SettingKey(projectId);
                if (setting.ExecuteScalar() is string settings)
                {
                    var configuration = JsonSerializer.Deserialize(settings, ProjectConfigurationJson.Default.ProjectConfiguration);
                    if (configuration is null || !string.IsNullOrEmpty(configuration.RemoteHost)) return null;
                }
            }

            ManagedProjectWorktree? managed = null;
            using (var worktrees = db.CreateCommand())
            {
                worktrees.Transaction = read;
                worktrees.CommandText = """
                    SELECT workspace_path, payload_json FROM managed_worktrees
                    WHERE project_id = $project LIMIT 4097;
                    """;
                worktrees.Parameters.AddWithValue("$project", projectId);
                using var rows = worktrees.ExecuteReader();
                var seen = 0;
                while (rows.Read())
                {
                    if (++seen > 4096 || OrdinarySpelling(rows.GetString(0)) is not { } path) return null;
                    if (!PathsEqual(path, registered)) continue;
                    if (managed is not null || ParseManagedWorktree(rows.GetString(1)) is not { } record ||
                        !string.IsNullOrEmpty(record.Host) || record.UsesCustomLayout ||
                        record.Checkouts is not [var checkout] || record.Links is not [] ||
                        OrdinarySpelling(record.ProjectPath) is not { } registeredPath || !PathsEqual(registeredPath, registered) ||
                        OrdinarySpelling(record.Root) is not { } root || !PathsEqual(root, registered) ||
                        OrdinarySpelling(record.ProjectRoot) is not { } source || !PathsEqual(source, projectRoot) ||
                        OrdinarySpelling(checkout.Source) is not { } checkoutSource || !PathsEqual(checkoutSource, projectRoot) ||
                        OrdinarySpelling(checkout.Path) is not { } checkoutPath || !PathsEqual(checkoutPath, registered))
                        return null;
                    managed = record;
                }
            }
            if (managed is null) return null;

            // Query only retained row identities and routing metadata. Archive
            // is deliberately not a filter; archived conversations retain refs.
            var matched = new HashSet<string>(StringComparer.Ordinal);
            var examined = new HashSet<string>(ProjectWorkspace.PathComparer) { registered };
            using (var references = db.CreateCommand())
            {
                references.Transaction = read;
                references.CommandText = """
                    SELECT t.thread_id, t.project_id, u.worktree_path,
                           json_extract(t.payload_json, '$.threadId'),
                           json_extract(t.payload_json, '$.projectId'),
                           json_extract(t.payload_json, '$.deviceLabel'),
                           json_type(t.payload_json, '$.importedConversation'),
                           json_type(t.payload_json, '$.localSideChatParentId'),
                           coalesce(json_extract(t.payload_json, '$.isBorrowedWorktree'), 0)
                    FROM threads t JOIN thread_ui_state u ON u.thread_id = t.thread_id
                    WHERE u.worktree_path IS NOT NULL LIMIT 4097;
                    """;
                using var rows = references.ExecuteReader();
                var seen = 0;
                while (rows.Read())
                {
                    if (++seen > 4096) return null;
                    var id = rows.GetString(0);
                    var sameProject = rows.GetString(1) == projectId;
                    if (sameProject && (rows.IsDBNull(3) || rows.GetString(3) != id ||
                        rows.IsDBNull(4) || rows.GetString(4) != projectId ||
                        rows.IsDBNull(5) || !IsLocalDeviceLabel(rows.GetString(5)))) return null;
                    var path = OrdinarySpelling(rows.GetString(2));
                    if (path is null)
                    {
                        if (sameProject) return null; // Alias/unknown spelling is not absence of a reference.
                        continue;
                    }
                    if (!PathsEqual(path, registered))
                    {
                        if (sameProject && examined.Add(path) && examined.Count > 128) return null;
                        continue;
                    }
                    if (!sameProject) return null;
                    if (id == threadId &&
                        (!NullJsonType(rows, 6) || !NullJsonType(rows, 7) || rows.GetInt64(8) != 0)) return null;
                    matched.Add(id);
                }
            }
            if (!matched.Contains(threadId)) return null;

            // Delegation records can own a worktree independently of a saved
            // sidebar row. Do not report zero/miscount if one is unaccounted for.
            using (var delegations = db.CreateCommand())
            {
                delegations.Transaction = read;
                delegations.CommandText = """
                    SELECT d.child_id, json_extract(d.payload_json, '$.worktreePath'), t.project_id
                    FROM delegated_tasks d LEFT JOIN threads t ON t.thread_id = d.parent_id LIMIT 4097;
                    """;
                using var rows = delegations.ExecuteReader();
                var seen = 0;
                while (rows.Read())
                {
                    if (++seen > 4096) return null;
                    var child = rows.IsDBNull(0) ? null : rows.GetString(0);
                    if (child == threadId) return null;
                    if (rows.IsDBNull(1)) continue;
                    var path = OrdinarySpelling(rows.GetString(1));
                    var sameProject = !rows.IsDBNull(2) && rows.GetString(2) == projectId;
                    if (path is null)
                    {
                        if (sameProject || rows.IsDBNull(2)) return null;
                        continue;
                    }
                    if (PathsEqual(path, registered))
                    {
                        if (!sameProject || child is null || !matched.Contains(child)) return null;
                    }
                    else if (sameProject && !examined.Contains(path)) return null;
                }
            }
            return new(registered, matched.Count - 1);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or JsonException or InvalidOperationException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            return null; // Unknown evidence is never an assertion of orphanhood.
        }
    }

    private static bool IsLocalDeviceLabel(string label) =>
        string.Equals(label, "local", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(label, Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    private static bool NullJsonType(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) || reader.GetString(column) == "null";

    private static bool PathsEqual(string first, string second) => ProjectWorkspace.PathComparer.Equals(first, second);

    // Only the platform's exact ordinary path spelling and one optional
    // trailing directory separator; no symlink, realpath or alias resolution.
    private static string? OrdinarySpelling(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.Any(char.IsControl)) return null;
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        if (Path.EndsInDirectorySeparator(trimmed) || !PathsEqual(trimmed, Path.GetFullPath(trimmed))) return null;
        return trimmed;
    }

}
