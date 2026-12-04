using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record ProviderSessionCheckpoint(string Scope, string SessionId, string LastTurnId, bool ImportedAnchor = false)
{
    // This is the same contract as transport resume. In particular, an
    // option-like identifier must not be passed as a CLI resume argument.
    public static bool IsNativeSessionId(string? value) => value is { Length: > 0 and <= 160 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');
}
public sealed record ProviderHandoff(string? NativeSessionId, string? Context, string? Strategy);

public static class ProviderHandoffPlanner
{
    private const int HistoryBudget = 16000;

    public static ProviderSessionCheckpoint? FindCheckpoint(IReadOnlyList<ChatTurnRecord> history, string scope,
        string? continuationScope = null)
    {
        // Checkpoints travel with the committed turn, including when history
        // is rolled back. A newer failed resume in the same group is a barrier
        // even when the next request uses another instance.
        foreach (var turn in history.Reverse())
        {
            if (turn.Execution is not { Started: true } execution) continue;
            var exact = execution.SessionScope == scope;
            var sameGroup = continuationScope is not null && execution.ContinuationScope == continuationScope;
            if (!exact && !sameGroup) continue;
            if (execution.Status != ThreadStatus.Completed || string.IsNullOrEmpty(turn.TurnId) ||
                execution.SessionId is not { } sessionId || !ProviderSessionCheckpoint.IsNativeSessionId(sessionId))
                return null;
            return new(scope, sessionId, turn.TurnId);
        }
        return null;
    }

    public static ProviderHandoff Plan(IReadOnlyList<ChatTurnRecord> history, string scope, ProviderSessionCheckpoint? checkpoint)
    {
        var contextStart = 0;
        string? session = null;
        if (checkpoint is { } stored && stored.Scope == scope && !string.IsNullOrEmpty(stored.LastTurnId) &&
            ProviderSessionCheckpoint.IsNativeSessionId(stored.SessionId))
        {
            var anchor = -1;
            for (var i = 0; i < history.Count; i++)
            {
                if (history[i].TurnId != stored.LastTurnId) continue;
                if (anchor >= 0)
                {
                    // No trustworthy way to tell which duplicate the checkpoint covered.
                    anchor = -1;
                    break;
                }
                anchor = i;
            }
            if (anchor >= 0 && IsNativeAnchor(history[anchor], stored))
            {
                session = stored.SessionId;
                contextStart = anchor + 1;
            }
        }
        if (contextStart == history.Count) return new(session, null, null);

        // Preserve the tail of the visible transcript. Provider-internal instructions and tool payloads are not replayed.
        var entries = new Stack<string>();
        var remaining = HistoryBudget;
        for (var i = history.Count - 1; i >= contextStart && remaining > 32; i--)
        {
            var turn = history[i];
            var entry = new StringBuilder(turn.Execution?.SenderThreadId is { } sender
                ? $"Message from conversation {sender}:\n" : "User:\n").Append(Tail(turn.UserMessage, 2500));
            if (turn.Attachments is { Count: > 0 })
                entry.Append("\nAttachments: ").Append(Tail(string.Join(", ", turn.Attachments.Select(item => item.Name)), 500));
            entry.Append("\nAssistant (").Append(turn.ProviderLabel).Append("):\n").Append(Tail(turn.AssistantMarkdown, 4000));
            var excerpt = Tail(entry.ToString(), remaining);
            entries.Push(excerpt);
            remaining -= excerpt.Length + 2;
        }
        var strategy = session is null ? "full_thread_summary" : "delta_since_target_last_seen";
        var prefix = session is null ? "Earlier conversation in this thread" : "Conversation since your last turn in this thread";
        var context = $"{prefix}. Use this transcript as context for the latest request.\n\n" + string.Join("\n\n", entries);
        return new(session, context, strategy);
    }

    private static bool IsNativeAnchor(ChatTurnRecord turn, ProviderSessionCheckpoint checkpoint) =>
        checkpoint.ImportedAnchor
            // The importer has already matched the external account/host/cwd.
            // Its visible synthetic row has no application-started session.
            ? turn.Execution is null or { Started: false, Status: ThreadStatus.Completed, SessionScope: null, SessionId: null }
            : turn.Execution is { Started: true, Status: ThreadStatus.Completed } execution &&
              execution.SessionId == checkpoint.SessionId;

    private static string Tail(string value, int limit) => value.Length <= limit ? value : "…" + value[^(limit - 1)..];
}
