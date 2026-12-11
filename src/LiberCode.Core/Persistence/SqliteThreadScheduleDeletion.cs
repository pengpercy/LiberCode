namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    public IReadOnlyList<(string ThreadId, string ProjectId, string IntentId)> ReadPendingThreadScheduleDeletes()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = """
            SELECT p.thread_id, p.project_id, p.intent_id FROM pending_thread_schedule_delete p
            WHERE NOT EXISTS (SELECT 1 FROM threads t WHERE t.thread_id = p.thread_id)
            ORDER BY p.thread_id LIMIT 64;
            """;
        using var reader = command.ExecuteReader();
        var result = new List<(string, string, string)>();
        while (reader.Read()) result.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return result;
    }

    public void CompleteThreadScheduleDelete(string threadId, string projectId, string intentId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = "DELETE FROM pending_thread_schedule_delete WHERE thread_id = $thread AND project_id = $project AND intent_id = $intent;";
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$intent", intentId);
        command.ExecuteNonQuery();
    }

    // Archive is intentionally not disappearance; an archived destination's
    // task stays listed, and the normal thread-availability guard handles it.
    public bool HasScheduledDestination(string threadId, string? projectId)
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 1;
        command.CommandText = "SELECT 1 FROM threads WHERE thread_id = $thread AND project_id = $project;";
        command.Parameters.AddWithValue("$thread", threadId);
        command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
        return command.ExecuteScalar() is not null;
    }
}
