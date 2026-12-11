using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>
    /// Creates a new conversation with the visible transcript <em>before</em> the
    /// selected prompt; the selected input is saved only as the new unsent draft.
    /// No native resume, workspace rewind, source edits or provider dispatch.
    /// </summary>
    public ThreadRecord? TryCreateComposerEditFork(string sourceThreadId, string beforeTurnId,
        string expectedPrompt, string title)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            conn.DefaultTimeout = 1;
            using var tx = conn.BeginTransaction(deferred: false);
            if (LoadThreadInternal(conn, tx, sourceThreadId) is not { } source) return null;

            int index = -1;
            for (var i = 0; i < source.Turns.Count; i++)
            {
                if (source.Turns[i].TurnId != beforeTurnId) continue;
                if (index >= 0) return null; // Duplicate target IDs are ambiguous.
                index = i;
            }
            if (index < 0) return null;
            var target = source.Turns[index];
            if (target.IsInherited || !ComposerPromptHistory.CanRecall(target) || target.UserMessage != expectedPrompt) return null;

            var selection = target.Execution?.Selection ?? source.Turns.Take(index).LastOrDefault(row =>
                row.Execution is { Started: true })?.Execution?.Selection ?? source.Selection;
            var history = source.Turns.Take(index).Select(VisibleTranscript).OfType<ChatTurnRecord>().ToArray();
            var fork = source with
            {
                ThreadId = $"thread:{Guid.NewGuid():N}", Title = title,
                Status = ThreadStatus.Idle, UpdatedRelative = "刚刚", LastActivityAt = DateTimeOffset.UtcNow,
                Selection = selection, RuntimeMode = RuntimeMode.ApprovalRequired, IsPinned = false, IsSettled = false,
                ImportedConversation = null, LocalSideChatParentId = null, ForkedFrom = new(source.ThreadId, target.TurnId),
                ParticipatingDrivers = history.Select(turn => Enum.TryParse<ProviderDriverKind>(turn.ProviderLabel, out var driver)
                    ? driver : selection.Driver).Append(selection.Driver).Distinct().ToArray(),
                Turns = history
            };

            var json = JsonSerializer.Serialize(fork, LiberCodeJsonContext.Default.ThreadRecord);
            UpsertThreadInternal(conn, tx, fork, json);
            if (WriteComposerDraft(conn, tx, fork.ThreadId, target.UserMessage, null, []) != 1) return null;
            AppendEventInternal(conn, tx, fork.ThreadId, "thread.forked", json);
            RebuildFtsInternal(conn, tx, fork);
            tx.Commit();
            return fork;
        }
    }

    private static ChatTurnRecord? VisibleTranscript(ChatTurnRecord turn)
    {
        if (turn.Execution is { Started: false }) return null;
        var user = turn.Execution?.IsAgentWake == true ? "" : turn.UserMessage;
        if (turn.Execution is { IsAgentWake: false, NativeFollowUps: { Count: > 0 } guidance })
            user = string.Join("\n\n", new[] { user }.Concat(guidance.Take(8))
                .Where(text => !string.IsNullOrWhiteSpace(text)));
        var answer = turn.WorkLog is { } work
            ? string.Join("\n\n", work.ProgressMessages.Select(message => message.Markdown)
                .Append(work.FinalMarkdown).Where(text => !string.IsNullOrWhiteSpace(text)))
            : turn.AssistantMarkdown;
        if (string.IsNullOrWhiteSpace(user) && string.IsNullOrWhiteSpace(answer)) return null;

        // Keep only visible conversation prose. A branch must not inherit
        // tool output, filesystem paths in metadata, native checkpoints,
        // queued/delivered receipts, or reply links into the source thread.
        return turn with
        {
            TurnId = $"turn:{Guid.NewGuid():N}", IsInherited = true, UserMessage = user, AssistantMarkdown = answer,
            WorkedDurationLabel = "", Activities = [], ReferencedFiles = [], Attachments = null, Execution = null,
            Notices = null, WorkLog = null, ReplyTo = null
        };
    }
}
