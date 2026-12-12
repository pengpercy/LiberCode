using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Stages only text in the empty composer of the durable owner of this choice.</summary>
    public bool TryStageCodexChoiceDraft(string threadId, string turnId, string instanceId, string scope,
        CodexAsyncQuestion expected, CodexAsyncQuestionItem expectedItem, string choice, string body)
    {
        if (string.IsNullOrWhiteSpace(body) || !expectedItem.Options.Contains(choice, StringComparer.Ordinal)) return false;
        using var connection = OpenConnection();
        connection.DefaultTimeout = 1;
        using var transaction = connection.BeginTransaction(deferred: false);
        if (LoadThreadInternal(connection, transaction, threadId) is not { ImportedConversation: null } thread ||
            thread.Turns.FirstOrDefault(turn => turn.TurnId == turnId) is not
                { IsInherited: false, Execution: { Status: ThreadStatus.Completed, NativeSessionConfirmed: true,
                    Selection.Driver: ProviderDriverKind.Codex, CodexAsyncQuestions: { } questions } execution } ||
            execution.Selection.InstanceId != instanceId || execution.SessionScope != scope ||
            execution.SessionId != expected.NativeThreadId ||
            thread.Turns.LastOrDefault(turn => turn.Execution is { Started: true })?.Execution is not
                { NativeSessionConfirmed: true } latest || latest.SessionId != execution.SessionId || latest.SessionScope != scope ||
            !questions.Any(source => source.NativeThreadId == expected.NativeThreadId &&
                source.NativeTurnId == expected.NativeTurnId && source.NativeItemId == expected.NativeItemId &&
                source.Questions.Any(item => item.Title == expectedItem.Title &&
                    item.Options.SequenceEqual(expectedItem.Options, StringComparer.Ordinal))))
            return false;

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandTimeout = 1;
        command.CommandText = """
            INSERT INTO composer_drafts (thread_id, body)
            SELECT t.thread_id, $body FROM threads t
            WHERE t.thread_id = $id AND NOT EXISTS (
                SELECT 1 FROM thread_ui_state u WHERE u.thread_id = t.thread_id AND u.is_archived = 1)
            ON CONFLICT(thread_id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$id", threadId);
        command.Parameters.AddWithValue("$body", body);
        var changed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return changed;
    }
}
