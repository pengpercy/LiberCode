using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record ProviderSessionCheckpoint(string Scope, string SessionId, string LastTurnId);
public sealed record ProviderHandoff(string? NativeSessionId, string? Context, string? Strategy);

public static class ProviderHandoffPlanner
{
    private const int HistoryBudget = 16000;

    public static ProviderSessionCheckpoint? FindCheckpoint(IReadOnlyList<ChatTurnRecord> history, string scope)
    {
        // Checkpoints travel with the turn that committed them, including when history is rolled back.
        foreach (var turn in history.Reverse())
        {
            if (turn.Execution is not { } execution || execution.SessionScope != scope) continue;
            return execution.SessionId is { } sessionId ? new(scope, sessionId, turn.TurnId) : null;
        }
        return null;
    }

    public static ProviderHandoff Plan(IReadOnlyList<ChatTurnRecord> history, string scope, ProviderSessionCheckpoint? checkpoint)
    {
        var contextStart = 0;
        string? session = null;
        if (checkpoint?.Scope == scope)
        {
            for (var i = history.Count - 1; i >= 0; i--)
            {
                if (history[i].TurnId != checkpoint.LastTurnId) continue;
                session = checkpoint.SessionId;
                contextStart = i + 1;
                break;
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

    private static string Tail(string value, int limit) => value.Length <= limit ? value : "…" + value[^(limit - 1)..];
}
