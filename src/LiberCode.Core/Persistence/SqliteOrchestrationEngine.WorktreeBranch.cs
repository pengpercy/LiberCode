namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public bool TryUpdateObservedWorktreeBranch(string threadId, string expectedPath, string? expectedBranch, string branch,
        (string Project, string Owner, string Checkout, Func<bool> StillBound)? alias = null)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            // An alias can be retargeted while waiting on another SQLite writer.
            // Reserve the write before the last local metadata-only link check.
            using var write = alias is null ? null : connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = write;
            command.CommandText = """
                UPDATE thread_ui_state SET branch = $branch
                WHERE thread_id = $id AND worktree_path = $path AND branch IS $previous
                """;
            if (alias is { } binding)
            {
                command.CommandText += """

                    AND EXISTS(SELECT 1 FROM threads WHERE thread_id = $id AND project_id = $project)
                    AND EXISTS(SELECT 1 FROM threads t JOIN thread_ui_state s ON t.thread_id = s.thread_id
                        WHERE t.thread_id = $owner AND t.project_id = $project AND s.worktree_path = $checkout
                          AND s.is_archived = 0)
                    """;
                command.Parameters.AddWithValue("$project", binding.Project);
                command.Parameters.AddWithValue("$owner", binding.Owner);
                command.Parameters.AddWithValue("$checkout", binding.Checkout);
                if (!binding.StillBound()) return false;
            }
            command.Parameters.AddWithValue("$id", threadId);
            command.Parameters.AddWithValue("$path", expectedPath);
            command.Parameters.AddWithValue("$branch", branch);
            command.Parameters.AddWithValue("$previous", (object?)expectedBranch ?? DBNull.Value);
            var updated = command.ExecuteNonQuery() == 1;
            write?.Commit();
            return updated;
        }
    }
}
