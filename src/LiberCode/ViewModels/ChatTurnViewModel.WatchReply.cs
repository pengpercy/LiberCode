using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Capture evidence against this live projection only. History lacks the
    // MCP server and assistant phases: never reconstruct them from text.
    private (TurnProgressMessage Note, TurnActivityItem Watch, string Final)? _pendingWatchReply;
    private TurnProgressViewModel? _watchReply;

    // Give the progress row to only one presenter. Disclosure (including
    // Find) must detach the collapsed content, not just change its opacity.
    public TurnProgressViewModel? CollapsedWatchReply => ShowWorkDetails ? null : _watchReply;

    internal void ObserveWatchReply(ToolActivityProjection tools, ProviderStreamEvent completion)
    {
        if (!IsLive || completion is not { Kind: ProviderStreamEventKind.Completed, CodexWatchReply: { } pair } ||
            tools.CompletedIndex(pair.WatchId) is not { } index || index != VisibleActivities.Count - 1 ||
            VisibleActivities[index].Item is not { Kind: ActivityKind.Tool, Lifecycle: TurnActivityLifecycle.Completed } watch ||
            _liveProgress.LastOrDefault() is not { } note || note.AfterActivityCount != index ||
            !pair.Matches(note.Markdown, StreamingText.Trim())) return;
        _pendingWatchReply = (note, watch, StreamingText.Trim());
    }

    private void SettleWatchReply(ChatTurnRecord saved)
    {
        var candidate = _pendingWatchReply;
        _pendingWatchReply = null;
        _watchReply = candidate is { } match &&
            saved.Execution is { Status: ThreadStatus.Completed, Selection.Driver: ProviderDriverKind.Codex } &&
            OrderedSteers.Count == 0 && saved.WorkLog is { IsContinuation: false } log &&
            log.ProgressMessages.LastOrDefault() == match.Note && log.FinalMarkdown == match.Final &&
            saved.Activities.Count == match.Note.AfterActivityCount + 1 && saved.Activities[^1] == match.Watch
                ? _workRows.OfType<TurnProgressViewModel>().LastOrDefault()
                : null;
        OnPropertyChanged(nameof(CollapsedWatchReply));
    }
}
