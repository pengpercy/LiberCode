using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool CanWriteMainConversation => ConversationSurfacePolicy.CanWriteMain(IsImportedPreview);

    private ThreadRecord? CurrentSideThread => SideThread is not { } side ? null :
        IsStaticPreview || IsViewingNativeAgent ? side :
            Threads.FirstOrDefault(thread => thread.ThreadId == side.ThreadId && !_archivedThreads.Contains(thread.ThreadId));

    private bool TryGetSideReplyScope(out ThreadRecord source, out ThreadRecord target)
    {
        source = Threads.FirstOrDefault(thread => thread.ThreadId == ActiveThread?.ThreadId &&
            !_archivedThreads.Contains(thread.ThreadId))!;
        target = CurrentSideThread!;
        return ConversationSurfacePolicy.CanReplyInSidePane(IsStaticPreview, IsViewingNativeAgent,
            source?.ThreadId, target?.ThreadId, source is not null, target is not null);
    }

    private ChatTurnViewModel? SideLiveTurn
    {
        get
        {
            if (CurrentSideThread is not { } thread || thread.Turns.LastOrDefault() is not { } turn ||
                !_turnModels.TryGetValue(turn.TurnId, out var live) || !live.IsLive ||
                !ConversationSurfacePolicy.CanUseLiveSideTurn(IsStaticPreview, IsViewingNativeAgent,
                    _liveRuns.ContainsKey(thread.ThreadId), turn.TurnId, live.Record.TurnId))
                return null;
            return live;
        }
    }

    public string SideConversationStatus
    {
        get
        {
            if (SideLiveTurn is { HasLiveActivity: true } live)
                return live.LiveActivityLabel;
            if (CurrentSideThread?.Turns.LastOrDefault() is not { } turn)
                return "";
            var notice = turn.Notices?.LastOrDefault(item => item.Kind is TurnNoticeKind.Interrupted or TurnNoticeKind.Failed);
            if (notice?.Detail is { Length: > 0 } message)
                return UiText.T(message);
            return turn.Execution is { } execution &&
                ProviderTurnPresentation.Label(execution.Status, execution.Started,
                    execution.ProviderCompletedAt is not null) is { } key ? UiText.T(key) : "";
        }
    }

    public ProviderDriverKind? SideConversationStatusDriver =>
        SideLiveTurn is { LiveActivityShowsProvider: true } live ? live.Driver : null;

    private void RefreshSideConversationPresentation(string? threadId = null)
    {
        if (threadId is not null && SideThread?.ThreadId != threadId) return;
        OnPropertyChanged(nameof(SideThreadPreview));
        OnPropertyChanged(nameof(SideConversationStatus));
        OnPropertyChanged(nameof(SideConversationStatusDriver));
        OnPropertyChanged(nameof(IsSideReplyAvailable));
        OnPropertyChanged(nameof(HasSideApproval));
        OnPropertyChanged(nameof(SideApproval));
    }
}
