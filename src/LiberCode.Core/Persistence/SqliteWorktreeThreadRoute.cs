using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    // A short read lease, not a lock or a write transaction. SQLite's data_version
    // is comparable only on the same still-open connection, and advances on
    // commits through other connections, including peers in another process.
    public sealed class MainWorktreeRouteEpoch : IDisposable
    {
        private readonly SqliteConnection _db;
        private readonly long _epoch;

        internal MainWorktreeRouteEpoch(SqliteConnection db, long epoch)
        {
            _db = db;
            _epoch = epoch;
        }

        public bool StillCurrent()
        {
            try { return ReadWorktreeRouteEpoch(_db) == _epoch; }
            catch (SqliteException) { return false; }
        }

        public void Dispose() => _db.Dispose();
    }

    public MainWorktreeRouteEpoch? ObserveMainWorktreeThreadRoute(string project, string location, string sourceId,
        string sourceDirectory, string? sourceBranch, string targetId, string path, string branch)
    {
        var options = new SqliteConnectionStringBuilder(_connectionString)
        {
            Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1
        };
        var db = new SqliteConnection(options.ToString());
        var adopted = false;
        try
        {
            db.Open();
            if (ReadWorktreeRouteEpoch(db) is not { } before ||
                !ReadWorktreeThreadRoute(db, project, location, sourceId, sourceDirectory, sourceBranch, targetId, path,
                    branch, mainCheckout: true) || ReadWorktreeRouteEpoch(db) != before) return null;
            var observation = new MainWorktreeRouteEpoch(db, before);
            adopted = true;
            return observation;
        }
        finally { if (!adopted) db.Dispose(); }
    }

    private static long? ReadWorktreeRouteEpoch(SqliteConnection db)
    {
        // No user rows on the UI thread; the full proof always happens off-thread.
        using var read = db.CreateCommand();
        read.CommandTimeout = 1;
        read.CommandText = "PRAGMA data_version;";
        return read.ExecuteScalar() is long epoch ? epoch : null;
    }

    // A picker snapshot can outlive an archive, project move, or another
    // window binding a second conversation. Never create or repair an owner.
    public bool ConfirmsWorktreeThreadRoute(string project, string location, string sourceId,
        string sourceDirectory, string? sourceBranch, string targetId, string path, string branch)
    {
        using var db = OpenConnection();
        db.DefaultTimeout = 1;
        return ReadWorktreeThreadRoute(db, project, location, sourceId, sourceDirectory, sourceBranch, targetId, path,
            branch, mainCheckout: false);
    }

    private static bool ReadWorktreeThreadRoute(SqliteConnection db, string project, string location, string sourceId,
        string sourceDirectory, string? sourceBranch, string targetId, string path, string branch, bool mainCheckout)
    {
        if (sourceId == targetId || !Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(location) ||
            mainCheckout && !ProjectWorkspace.PathComparer.Equals(location, path) && !ProjectWorkspace.ContainsFolder(path, location))
            return false;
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
                   AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id),
                   CASE WHEN s.worktree_path IS NULL AND t.project_id = $project AND COALESCE(s.is_archived, 0) = 0
                       AND NOT EXISTS (SELECT 1 FROM delegated_tasks d WHERE d.child_id = t.thread_id) THEN 1 ELSE 0 END,
                   CASE WHEN t.thread_id = $target THEN t.payload_json END
            FROM threads t LEFT JOIN thread_ui_state s ON t.thread_id = s.thread_id
            WHERE t.thread_id = $source OR s.worktree_path IS NOT NULL
                OR ($main AND t.project_id = $project AND COALESCE(s.is_archived, 0) = 0)
            LIMIT 4097;
            """;
        read.Parameters.Clear();
        read.Parameters.AddWithValue("$project", project);
        read.Parameters.AddWithValue("$source", sourceId);
        read.Parameters.AddWithValue("$target", targetId);
        read.Parameters.AddWithValue("$main", mainCheckout);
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
            if (mainCheckout)
            {
                // Any other still-active root conversation in this project is ambiguous,
                // even if it has no branch label. Do not auto-select by recency or names.
                if (rows.GetBoolean(4))
                {
                    if (target || id != targetId || rows.IsDBNull(2) || rows.GetString(2) != branch || rows.IsDBNull(5) ||
                        JsonSerializer.Deserialize(rows.GetString(5), LiberCodeJsonContext.Default.ThreadRecord) is not
                            { ImportedConversation: null, LocalSideChatParentId: null, ForkedFrom: null, IsBorrowedWorktree: false })
                        return false;
                    target = true;
                }
                else if (!rows.IsDBNull(1) && Path.IsPathFullyQualified(directory) && ProjectMachine.Local.SamePath(directory, path))
                    return false; // a conflicting explicit worktree binding is not a root owner
                continue;
            }
            if (!Path.IsPathFullyQualified(directory) || !ProjectMachine.Local.SamePath(directory, path)) continue;
            if (target || id != targetId || !rows.GetBoolean(3) || rows.IsDBNull(1) || directory != path ||
                rows.IsDBNull(2) || rows.GetString(2) != branch) return false;
            target = true;
        }
        return source && target;
    }
}
