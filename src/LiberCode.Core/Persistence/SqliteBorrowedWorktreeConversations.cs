using System.Text.Json;
using LiberCode.Contracts;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record BorrowedWorktreeConversation(ThreadRecord Thread, string WorktreePath, string Branch, bool Created);

public sealed partial class SqliteOrchestrationEngine
{
    // Git owner/path proof is observed before this local application-state
    // transaction. No Git or filesystem writes belong in this method.
    public BorrowedWorktreeConversation? TryBorrowRegisteredWorktree(string projectId, string projectName,
        string projectLocation, string title, ModelSelection selection, string checkoutRoot, string registeredBranch)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(projectName) ||
            string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(registeredBranch) ||
            registeredBranch.Any(char.IsControl) || registeredBranch.StartsWith("libercode/session-", StringComparison.Ordinal) ||
            NormalizeDirectory(checkoutRoot) is not { } canonical || NormalizeDirectory(projectLocation) is not { } projectPath ||
            DatabasePathComparer.Equals(canonical, projectPath)) return null;

        lock (_sync)
        {
            using var connection = OpenConnection();
            connection.DefaultTimeout = 1;
            using var transaction = connection.BeginTransaction(deferred: false);
            using var read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = "SELECT value FROM app_settings WHERE key = $projectLocation;";
            read.Parameters.AddWithValue("$projectLocation", "project.location:" + projectId);
            if (read.ExecuteScalar() is not string saved || !DatabasePathComparer.Equals(NormalizeDirectory(saved), projectPath))
                return null;

            read.CommandText = """
                SELECT 1 FROM app_settings WHERE key = 'project.settings:' || $project
                  AND CASE WHEN json_valid(value) THEN
                      COALESCE(json_extract(value, '$.archived'),0) <> 0 OR
                      COALESCE(json_extract(value, '$.remoteHost'),'') <> '' ELSE 1 END;
                """;
            read.Parameters.Clear();
            read.Parameters.AddWithValue("$project", projectId);
            if (read.ExecuteScalar() is not null) return null;
            read.CommandText = """
                SELECT value FROM app_settings WHERE key LIKE 'project.location:%'
                  AND key <> 'project.location:' || $project LIMIT 4097;
                """;
            using (var locations = read.ExecuteReader())
            {
                var count = 0;
                while (locations.Read())
                    if (++count > 4096 || DatabasePathComparer.Equals(NormalizeDirectory(locations.GetString(0)), canonical)) return null;
            }
            read.CommandText = "SELECT workspace_path FROM managed_worktrees LIMIT 4097;";
            read.Parameters.Clear();
            using (var rows = read.ExecuteReader())
            {
                var count = 0;
                while (rows.Read())
                    if (++count > 4096 || DatabasePathComparer.Equals(NormalizeDirectory(rows.GetString(0)), canonical)) return null;
            }

            read.CommandText = """
                SELECT s.thread_id, s.worktree_path, s.branch, s.is_archived
                FROM thread_ui_state s WHERE s.worktree_path IS NOT NULL LIMIT 4097;
                """;
            string? existing = null;
            using (var rows = read.ExecuteReader())
            {
                var count = 0;
                while (rows.Read())
                {
                    if (++count > 4096) return null;
                    if (!DatabasePathComparer.Equals(NormalizeDirectory(rows.GetString(1)), canonical)) continue;
                    if (existing is not null || rows.IsDBNull(2) || rows.GetString(2) != registeredBranch || rows.GetBoolean(3))
                        return null;
                    existing = rows.GetString(0);
                }
            }
            if (existing is not null)
            {
                if (LoadThreadInternal(connection, transaction, existing) is not { } owner || owner.ProjectId != projectId ||
                    owner.ImportedConversation is not null || owner.LocalSideChatParentId is not null || owner.ForkedFrom is not null)
                    return null;
                read.CommandText = "SELECT 1 FROM delegated_tasks WHERE child_id = $owner;";
                read.Parameters.AddWithValue("$owner", existing);
                if (read.ExecuteScalar() is not null) return null;
                return new(owner, canonical, registeredBranch, false);
            }

            var id = $"thread:{Guid.NewGuid():N}";
            var stamp = DateTimeOffset.UtcNow;
            var monogram = projectName[..Math.Min(2, projectName.Length)].ToUpperInvariant();
            var record = new ThreadRecord(id, projectId, projectName, monogram, title, Environment.MachineName,
                ThreadStatus.Idle, "刚刚", selection, RuntimeMode.ApprovalRequired, InteractionMode.Default,
                IsPinned: false, IsSettled: false, ParticipatingDrivers: [selection.Driver], Turns: [])
            { LastActivityAt = stamp, IsBorrowedWorktree = true };
            var payload = JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(connection, transaction, record, payload);
            AppendEventInternal(connection, transaction, id, "thread.created", payload);
            RebuildFtsInternal(connection, transaction, record);

            read.CommandText = """
                INSERT INTO thread_ui_state (thread_id, is_pinned, is_settled, is_archived, snoozed_until,
                    auto_settle, sort_index, branch, worktree_path, settled_at)
                VALUES ($id, 0, 0, 0, NULL, 1, NULL, $branch, $path, NULL);
                """;
            read.Parameters.AddWithValue("$id", id);
            read.Parameters.AddWithValue("$branch", registeredBranch);
            read.Parameters.AddWithValue("$path", canonical);
            if (read.ExecuteNonQuery() != 1) return null;
            transaction.Commit();
            return new(record, canonical, registeredBranch, true);
        }

        static string? NormalizeDirectory(string input)
        {
            try { return Path.IsPathFullyQualified(input) && !input.Any(char.IsControl)
                    ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(input)) : null; }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
        }
    }
}
