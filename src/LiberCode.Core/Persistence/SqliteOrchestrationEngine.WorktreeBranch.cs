namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public bool TryUpdateObservedWorktreeBranch(string threadId, string expectedPath, string? expectedBranch, string branch)
    {
        lock (_sync)
        {
            using var connection = OpenConnection();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE thread_ui_state SET branch = $branch
                WHERE thread_id = $id AND worktree_path = $path AND branch IS $previous;
                """;
            command.Parameters.AddWithValue("$id", threadId);
            command.Parameters.AddWithValue("$path", expectedPath);
            command.Parameters.AddWithValue("$branch", branch);
            command.Parameters.AddWithValue("$previous", (object?)expectedBranch ?? DBNull.Value);
            return command.ExecuteNonQuery() == 1;
        }
    }
}
