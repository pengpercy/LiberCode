using System.Globalization;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record ProviderSessionCheckpoint(string Scope, string SessionId, string LastTurnId, bool ImportedAnchor = false)
{
    // Only a lookup using the caller's configured group can authorize a
    // foreign anchor or make a matching foreign attempt supersede this result.
    internal (string TargetScope, string Group)? ContinuationLookup { get; init; }

    // This is the same contract as transport resume. In particular, an
    // option-like identifier must not be passed as a CLI resume argument.
    public static bool IsNativeSessionId(string? value) => value is { Length: > 0 and <= 160 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');
}
public sealed record ProviderHandoff(string? NativeSessionId, string? Context, string? Strategy);

public static class ProviderHandoffPlanner
{
    private const int ContextBudgetBytes = 16_000;
    private const int AttachmentLabelBudgetBytes = 500;
    private const string OmittedEarlier = "[Earlier visible turns omitted to fit the portable context budget.]\n\n";

    public static ProviderSessionCheckpoint? FindCheckpoint(IReadOnlyList<ChatTurnRecord> history, string scope,
        string? continuationScope = null)
    {
        if (string.IsNullOrWhiteSpace(scope)) return null;
        // Checkpoints travel with the committed turn, including when history
        // is rolled back. A newer failed resume in the same group is a barrier
        // even when the next request uses another instance.
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var turn = history[i];
            if (turn.Execution is not { Started: true } execution) continue;
            var exact = execution.SessionScope == scope;
            var sameGroup = !string.IsNullOrWhiteSpace(continuationScope) && execution.ContinuationScope == continuationScope;
            if (!exact && !sameGroup) continue;
            if (execution.Status != ThreadStatus.Completed || string.IsNullOrWhiteSpace(turn.TurnId) ||
                string.IsNullOrWhiteSpace(execution.SessionScope) ||
                execution.SessionId is not { } sessionId || !ProviderSessionCheckpoint.IsNativeSessionId(sessionId))
                return null;
            return new(scope, sessionId, turn.TurnId)
            {
                ContinuationLookup = string.IsNullOrWhiteSpace(continuationScope) ? null : (scope, continuationScope)
            };
        }
        return null;
    }

    public static ProviderHandoff Plan(IReadOnlyList<ChatTurnRecord> history, string scope, ProviderSessionCheckpoint? checkpoint)
    {
        var contextStart = 0;
        string? session = null;
        if (!string.IsNullOrWhiteSpace(scope) && checkpoint is { } stored &&
            stored.Scope == scope && !string.IsNullOrWhiteSpace(stored.LastTurnId) &&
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
            if (anchor >= 0 && IsNativeAnchor(history[anchor], stored) && !HasNewerMatchingAttempt(history, anchor, stored))
            {
                session = stored.SessionId;
                contextStart = anchor + 1;
            }
        }
        if (contextStart == history.Count) return new(session, null, null);

        // Prefer the newest contiguous suffix of the visible conversation.
        // Budget the complete UTF-8 context, including framing and separators.
        // Clip field text, never the role header of an individual entry.
        var strategy = session is null ? "full_thread_summary" : "delta_since_target_last_seen";
        var prefix = session is null ? "Earlier conversation in this thread" : "Conversation since your last turn in this thread";
        var framing = $"{prefix}. Use this transcript as context for the latest request.\n\n";
        var remaining = ContextBudgetBytes - Encoding.UTF8.GetByteCount(framing) - Encoding.UTF8.GetByteCount(OmittedEarlier);
        var entries = new Stack<string>();
        var omitted = false;
        for (var i = history.Count - 1; i >= contextStart; i--)
        {
            var turn = history[i];
            var entry = new StringBuilder(turn.Execution?.SenderThreadId is { } sender
                ? $"Message from conversation {DisplayLabel(sender)}:\n" : "User:\n").Append(Tail(turn.UserMessage, 2500));
            if (turn.Attachments is { Count: > 0 })
                entry.Append("\nAttachments: ").Append(AttachmentLabels(turn.Attachments));
            entry.Append("\nAssistant (").Append(DisplayLabel(turn.ProviderLabel)).Append("):\n").Append(Tail(turn.AssistantMarkdown, 4000));
            var rendered = entry.ToString();
            var cost = Encoding.UTF8.GetByteCount(rendered) + (entries.Count == 0 ? 0 : 2);
            if (cost > remaining)
            {
                omitted = true;
                break;
            }
            entries.Push(rendered);
            remaining -= cost;
        }

        return new(session, framing + (omitted ? OmittedEarlier : "") + string.Join("\n\n", entries), strategy);
    }

    private static bool HasNewerMatchingAttempt(IReadOnlyList<ChatTurnRecord> history, int anchor,
        ProviderSessionCheckpoint checkpoint)
    {
        // A cached checkpoint is not a guarantee: the live admission history
        // can show a newer failed, invalid, or different session attempt.
        for (var index = anchor + 1; index < history.Count; index++)
            if (history[index].Execution is { Started: true } execution &&
                (execution.SessionScope == checkpoint.Scope || IsContinuationMatch(execution, checkpoint)))
                return true;
        return false;
    }

    private static bool IsContinuationMatch(TurnExecutionInfo execution, ProviderSessionCheckpoint checkpoint) =>
        checkpoint.ContinuationLookup is { } lookup && lookup.TargetScope == checkpoint.Scope &&
        lookup.Group == execution.ContinuationScope;

    private static bool IsNativeAnchor(ChatTurnRecord turn, ProviderSessionCheckpoint checkpoint) =>
        checkpoint.ImportedAnchor
            // The importer has already matched the external account/host/cwd.
            // Its visible synthetic row has no application-started session.
            ? turn.Execution is null or { Started: false, Status: ThreadStatus.Completed, SessionScope: null, SessionId: null }
            : turn.Execution is { Started: true, Status: ThreadStatus.Completed } execution &&
              execution.SessionId == checkpoint.SessionId && !string.IsNullOrWhiteSpace(execution.SessionScope) &&
              (execution.SessionScope == checkpoint.Scope || IsContinuationMatch(execution, checkpoint));

    private static string AttachmentLabels(IReadOnlyList<MessageAttachment> attachments)
    {
        const string ellipsis = "…"; // three UTF-8 bytes
        var output = new StringBuilder();
        var used = 0;
        var ellipsisStart = 0;
        for (var index = 0; index < attachments.Count; index++)
        {
            if ((index > 0 && !Append(", ")) || !Append(attachments[index]?.Name ?? ""))
            {
                output.Length = ellipsisStart;
                output.Append(ellipsis);
                break;
            }
        }

        return output.ToString();

        bool Append(string label)
        {
            foreach (var rune in label.EnumerateRunes())
            {
                // A display label is metadata, not another transcript line.
                // Neutralize CR/LF, Unicode line breaks and invisible format
                // controls without touching the user's actual message text.
                var visible = Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? new Rune(' ') : rune;
                used += visible.Utf8SequenceLength;
                if (used > AttachmentLabelBudgetBytes) return false;
                output.Append(visible.ToString());
                if (used <= AttachmentLabelBudgetBytes - 3) ellipsisStart = output.Length;
            }
            return true;
        }
    }

    private static string DisplayLabel(string value) => Tail(value.Replace('\r', ' ').Replace('\n', ' '), 256);

    private static string Tail(string value, int byteLimit)
    {
        if (Encoding.UTF8.GetByteCount(value) <= byteLimit) return value;
        const string ellipsis = "…";
        var remaining = byteLimit - Encoding.UTF8.GetByteCount(ellipsis);
        var start = value.Length;
        while (start > 0)
        {
            Rune.DecodeLastFromUtf16(value.AsSpan(0, start), out var rune, out var consumed);
            if (consumed == 0 || rune.Utf8SequenceLength > remaining) break;
            start -= consumed;
            remaining -= rune.Utf8SequenceLength;
        }
        // If the cut falls between CR and LF, omit that entire separator.
        if (start > 0 && start < value.Length && value[start - 1] == '\r' && value[start] == '\n')
            start++;
        return ellipsis + value[start..];
    }
}
