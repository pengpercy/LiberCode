using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Narrow native slice of the frozen turnFoldReplies rule: ordinary saved
    // prose followed by a thin sign-off, with no actual work. Native progress
    // records do not carry the T3 phase/delivery fields; do not infer them or
    // attempt to classify arbitrary Markdown, subagents or housekeeping tools.
    private bool ShowSubstantiveProgressWithoutWorkFold
    {
        get
        {
            if (IsLive || IsReadOnlyConversation || Record.IsInherited || HasHistoricalAgents ||
                Record.Execution is not { Started: true, Status: ThreadStatus.Completed,
                    IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null,
                    ScheduledPrompt: null, ComposerQueueId: null, UsageLimit: null,
                    UsageLimitAnchor: null, UsageLimitRecoveryOf: null, ProviderRetry: null,
                    ResumeRefusal: null, ProviderRequestTooLarge: false, ProviderStreamEndedEarly: false,
                    CodexUserStoppedNativeTurnId: null, ClaudeContextCompaction: null,
                    ClaudeChecklistReplaces: null, ClaudeUnreadGuideAtStop: null,
                    Handoff: null, FreshContext: false, ContextTransferAttached: false,
                    SharedContinuation: false } execution ||
                execution.DeliveredTaskIds is { Count: > 0 } ||
                execution.CodexAsyncQuestions is { Count: > 0 } ||
                Record.Activities.Count != 0 || VisibleActivities.Count != 0 ||
                DisplaySteers.Count != 0 || Record.ReferencedFiles.Count != 0 ||
                Record.Attachments is { Count: > 0 } ||
                Record.Notices is { Count: > 0 } || Record.ReplyTo is not null ||
                string.IsNullOrWhiteSpace(Record.UserMessage) ||
                Record.WorkLog is not { IsContinuation: false, ProgressMessages.Count: > 0 and <= 16 } log ||
                _workRows is not [TurnProgressViewModel row] || row.Message.AfterActivityCount != 0)
                return false;

            // Every stored note must still name this exact no-work sequence.
            // A hidden activity or a second substantive row never qualifies.
            TurnProgressMessage? earlier = null;
            foreach (var note in log.ProgressMessages)
            {
                if (note.AfterActivityCount != 0 || note.Markdown.Length > 400) return false;
                if (string.IsNullOrWhiteSpace(note.Markdown)) continue;
                if (earlier is not null) return false;
                earlier = note;
            }
            if (earlier is null || earlier != row.Message ||
                !TryPlainFoldProse(earlier.Markdown, 400, out var reply) ||
                !TryPlainFoldProse(log.FinalMarkdown, 260, out var final) ||
                reply.Length < 180 || reply.Length * 2 < final.Length * 3 ||
                IsConservativeInterimOpener(reply))
                return false;

            // Only coherent original native transcript shapes. Empty/blank
            // progress remains in storage but never creates another body.
            if (Record.AssistantMarkdown.Length > 7_000) return false;
            return string.Equals(Record.AssistantMarkdown, earlier.Markdown + "\n\n" + log.FinalMarkdown,
                    StringComparison.Ordinal) ||
                string.Equals(Record.AssistantMarkdown, string.Join("\n\n",
                    log.ProgressMessages.Select(note => note.Markdown).Append(log.FinalMarkdown)
                        .Where(text => text.Length > 0)), StringComparison.Ordinal);
        }
    }

    private static bool TryPlainFoldProse(string source, int max, out string trimmed)
    {
        trimmed = "";
        if (source.Length == 0 || source.Length > max) return false;
        var text = source.Trim(' ');
        if (text.Length == 0 || !char.IsAsciiLetter(text[0])) return false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            // Plain single-line prose, not Markdown, file paths, URI-like
            // tokens, list starts or rich structure. Existing renderer
            // and raw source remain authoritative.
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not (' ' or '.' or ',' or ';' or '!' or '?' or '\'' or '-'))
                return false;
            if (ch == '.' && index + 1 < text.Length && text[index + 1] != ' ') return false;
        }
        trimmed = text;
        return true;
    }

    private static bool IsConservativeInterimOpener(string reply)
    {
        // A strict subset of frozen non-narration text: leave every
        // first-person opener folded rather than inventing a phase from
        // prose, including cases whose T3 typed phase may be absent locally.
        return reply.StartsWith("I ", StringComparison.OrdinalIgnoreCase) ||
            reply.StartsWith("I'", StringComparison.OrdinalIgnoreCase) ||
            reply.StartsWith("We ", StringComparison.OrdinalIgnoreCase) ||
            reply.StartsWith("We'", StringComparison.OrdinalIgnoreCase) ||
            reply.StartsWith("Let ", StringComparison.OrdinalIgnoreCase) ||
            reply.StartsWith("Let's ", StringComparison.OrdinalIgnoreCase) ||
            reply.StartsWith("Now ", StringComparison.OrdinalIgnoreCase);
    }

    private void NotifySubstantiveProgressFoldChanged(bool previous)
    {
        if (previous == ShowSubstantiveProgressWithoutWorkFold) return;
        OnPropertyChanged(nameof(ShowWorkHeader));
        OnPropertyChanged(nameof(ShowWorkDetails));
        OnPropertyChanged(nameof(ShowWorkRowsDisclosure));
        OnPropertyChanged(nameof(PresentedWorkRows));
        OnPropertyChanged(nameof(ShowWorkImages));
        OnPropertyChanged(nameof(ShowCollapsedSteers));
    }
}
