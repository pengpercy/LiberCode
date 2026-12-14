using System.Text.Json;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ProjectWorkspaceConflictError(string ConflictingProjectId, string WorkspaceRoot)
{
    public string Message => $"Active project '{ConflictingProjectId}' already exists for workspace root '{WorkspaceRoot}'.";
}

public sealed partial class SqliteOrchestrationEngine
{
    // Add Local Project has already checked the directory. Recheck ownership in the
    // writer transaction: another window may have registered it after our UI loaded.
    // This is insert-only; it never retargets a project or claims an existing draft.
    public bool TryRegisterLocalProject(string id, string location, out ProjectWorkspaceConflictError? conflict)
    {
        conflict = null;
        if (!Guid.TryParseExact(id, "N", out _) || NormalizeRoot(location) is not { } root) return false;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Compare in managed code, not SQLite NOCASE. Bound both the inventory
        // and the matching legacy registrations; never accept a truncated scan.
        command.CommandText = """
            SELECT CASE WHEN length(CAST(key AS BLOB)) <= 1024 THEN substr(key, length('project.location:') + 1) END,
                   CASE WHEN length(CAST(value AS BLOB)) <= 131072 THEN value END
            FROM app_settings WHERE key GLOB 'project.location:*' LIMIT 4096;
            """;
        var matches = new List<string>();
        using (var rows = command.ExecuteReader())
        {
            var seen = 0;
            while (rows.Read())
            {
                if (++seen >= 4096 || rows.IsDBNull(0) || rows.IsDBNull(1)) return false;
                var owner = rows.GetString(0);
                if (owner == id) return false;
                var saved = rows.GetString(1);
                if (saved.Length > 32768 || saved == "~" || saved.Length > 1 && saved[0] == '~' &&
                    Path.EndsInDirectorySeparator(saved[..2])) return false;
                if (!ProjectWorkspace.PathComparer.Equals(NormalizeRoot(saved), root)) continue;
                if (string.IsNullOrWhiteSpace(owner) || matches.Count >= 16) return false;
                matches.Add(owner);
            }
        }

        // A remote checkout may legitimately have the same path. Missing settings
        // mean local defaults; unreadable settings cannot establish a remote owner.
        command.CommandText = """
            SELECT CASE WHEN length(CAST(value AS BLOB)) <= 262144 THEN value END
            FROM app_settings WHERE key = $key;
            """;
        var key = command.Parameters.Add("$key", SqliteType.Text);
        string? localOwner = null;
        foreach (var owner in matches)
        {
            key.Value = ProjectConfiguration.SettingKey(owner);
            if (command.ExecuteScalar() is { } stored)
            {
                if (stored is not string json) return false;
                try
                {
                    var config = JsonSerializer.Deserialize(json, ProjectConfigurationJson.Default.ProjectConfiguration);
                    if (config is null) return false;
                    if (!string.IsNullOrWhiteSpace(config.RemoteHost)) continue;
                }
                catch (JsonException) { return false; }
            }
            // Archived projects still own their roots; normal same-window
            // unarchive and reopen take the existing ProjectOption path instead.
            if (localOwner is not null) return false;
            localOwner = owner;
        }
        if (localOwner is not null)
        {
            conflict = new(localOwner, root);
            return false;
        }

        command.CommandText = "INSERT INTO app_settings (key, value) VALUES ($key, $root);";
        key.Value = "project.location:" + id;
        command.Parameters.AddWithValue("$root", root);
        if (command.ExecuteNonQuery() != 1) return false;
        transaction.Commit();
        return true;

        static string? NormalizeRoot(string path)
        {
            if (path.Length is 0 or > 32768 || WorkspaceFolderPaste.IsNetwork(path) || !Path.IsPathFullyQualified(path))
                return null;
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
        }
    }
}
