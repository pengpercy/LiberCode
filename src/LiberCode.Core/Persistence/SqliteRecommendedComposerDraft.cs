namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Inserts only unsent text after an explicit selection from a menu opened for this thread.</summary>
    public bool TryInsertRecommendedComposerDraft(string offeredThreadId, string? activeThreadId,
        string visibleDraftText, bool hasReply, bool hasAttachments, string localizedBody)
    {
        if (!string.Equals(offeredThreadId, activeThreadId, StringComparison.Ordinal) ||
            visibleDraftText.Length != 0 || hasReply || hasAttachments)
            return false;

        // This is a conditional insert, so a concurrent writer's draft also wins
        // when it hasn't been observed by the active composer yet.
        return TryInsertEmptyComposerDraftText(offeredThreadId, localizedBody);
    }

    /// <summary>Copies the confirmed local goal into an empty, unsent draft without sending it.</summary>
    public bool TryInsertGoalRecommendationDraft(string threadId, string expectedGoalRevision, string localizedBody)
    {
        if (string.IsNullOrWhiteSpace(expectedGoalRevision) || string.IsNullOrWhiteSpace(localizedBody)) return false;
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 1;
        // The revision check and empty composer slot are in the same SQLite write.
        cmd.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            SELECT t.thread_id, $body FROM threads AS t
            INNER JOIN thread_goals AS g ON g.thread_id = t.thread_id
            WHERE t.thread_id = $id AND g.revision = $revision AND g.objective IS NOT NULL
            ON CONFLICT(thread_id) DO NOTHING;
            """;
        cmd.Parameters.AddWithValue("$id", threadId);
        cmd.Parameters.AddWithValue("$revision", expectedGoalRevision);
        cmd.Parameters.AddWithValue("$body", localizedBody);
        return cmd.ExecuteNonQuery() == 1;
    }
}
