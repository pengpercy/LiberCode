using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed record ThreadGoalSnapshot(string? Objective, string? Revision);

public enum ThreadGoalChange
{
    Applied,
    Unchanged,
    InvalidObjective,
    Conflict,
    ThreadUnavailable,
}

public sealed partial class SqliteOrchestrationEngine
{
    public const int ThreadGoalMaxLength = 4096;

    private const string ThreadGoalSchema = """
        CREATE TABLE IF NOT EXISTS thread_goals (
            thread_id TEXT PRIMARY KEY,
            objective TEXT,
            revision TEXT NOT NULL
        );
        CREATE TRIGGER IF NOT EXISTS cleanup_deleted_thread_goals
        AFTER DELETE ON threads
        BEGIN
            DELETE FROM thread_goals WHERE thread_id = OLD.thread_id;
        END;
        """;

    public static string? NormalizeThreadGoal(string? input)
    {
        var goal = input?.Trim();
        if (goal is null || goal.Length is 0 or > ThreadGoalMaxLength)
            return null;
        for (var i = 0; i < goal.Length; i++)
        {
            if (char.IsControl(goal[i]) && goal[i] is not ('\r' or '\n' or '\t'))
                return null;
            if (char.IsHighSurrogate(goal[i]) && i + 1 < goal.Length && char.IsLowSurrogate(goal[i + 1]))
                i++;
            else if (char.IsSurrogate(goal[i]))
                return null;
        }
        return goal;
    }

    public ThreadGoalSnapshot? ReadThreadGoal(string threadId)
    {
        using var conn = OpenConnection();
        return ReadThreadGoal(conn, null, threadId);
    }

    /// <summary>Edits local metadata only. An explicit null clears the objective.</summary>
    public ThreadGoalChange SetThreadGoal(string threadId, string? expectedRevision, string? objective)
    {
        if (objective is not null)
        {
            objective = NormalizeThreadGoal(objective);
            if (objective is null)
                return ThreadGoalChange.InvalidObjective;
        }

        lock (_sync)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction(deferred: false);
            var current = ReadThreadGoal(conn, tx, threadId);
            if (current is null)
                return ThreadGoalChange.ThreadUnavailable;
            if (!string.Equals(current.Revision, expectedRevision, StringComparison.Ordinal))
                return ThreadGoalChange.Conflict;
            if (string.Equals(current.Objective, objective, StringComparison.Ordinal))
                return ThreadGoalChange.Unchanged;

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            // A cleared row keeps its revision, so an older empty dialog stays stale.
            cmd.CommandText = """
                INSERT INTO thread_goals (thread_id, objective, revision) VALUES ($id, $objective, $revision)
                ON CONFLICT (thread_id) DO UPDATE SET objective = excluded.objective, revision = excluded.revision;
                """;
            cmd.Parameters.AddWithValue("$id", threadId);
            cmd.Parameters.AddWithValue("$objective", (object?)objective ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$revision", Guid.NewGuid().ToString("N"));
            cmd.ExecuteNonQuery();
            tx.Commit();
            return ThreadGoalChange.Applied;
        }
    }

    private static ThreadGoalSnapshot? ReadThreadGoal(SqliteConnection conn, SqliteTransaction? tx, string threadId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT g.objective, g.revision FROM threads AS t
            LEFT JOIN thread_goals AS g ON g.thread_id = t.thread_id
            WHERE t.thread_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", threadId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        return new(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }
}
