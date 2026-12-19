using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

/// <summary>A button press is scoped to this one thread and one owned run.</summary>
public sealed class ComposerStopTarget
{
    internal ComposerStopTarget(string threadId, CancellationTokenSource owner) =>
        (ThreadId, Owner) = (threadId, owner);

    internal string ThreadId { get; }
    internal CancellationTokenSource Owner { get; }
}

public sealed partial class MainWindowViewModel
{
    private readonly ComposerRunStopState _composerRunStops = new();
    private readonly Dictionary<string, CancellationTokenSource> _resumeQueueAfterStop = new(StringComparer.Ordinal);

    public bool CanQueueOrdinarySendWhileStopping => IsActiveThreadStopping && !HasProviderQuestion;
    public bool CanSendOrdinaryFollowUp => CanSendActiveFollowUp || CanQueueOrdinarySendWhileStopping;

    private bool ConsumeQueueResumeAfterStop(string threadId, CancellationTokenSource owner) =>
        _resumeQueueAfterStop.TryGetValue(threadId, out var requested) && ReferenceEquals(owner, requested) &&
        _resumeQueueAfterStop.Remove(threadId);

    public ComposerStopTarget? ActiveComposerStopTarget => ActiveThread is { } thread &&
        ComposerStopOwner(thread.ThreadId) is { } owner ? new(thread.ThreadId, owner) : null;

    public bool IsActiveThreadStopping => !IsActiveThreadSettling && ActiveThread is { } thread &&
        _composerRunStops.IsStopping(thread.ThreadId, ComposerStopOwner(thread.ThreadId));

    public bool CanRequestActiveRunStop => !IsActiveThreadSettling && !IsActiveThreadStopping &&
        ActiveThread is { } thread && ComposerStopOwner(thread.ThreadId) is { IsCancellationRequested: false };

    private CancellationTokenSource? ComposerStopOwner(string threadId) =>
        _liveRuns.GetValueOrDefault(threadId) ?? _simulatedRuns.GetValueOrDefault(threadId);

    private bool ShouldSuppressComposerSendAfterStop => ActiveThread is { } thread &&
        _composerRunStops.SuppressesSend(thread.ThreadId);

    private bool TryLatchComposerStop(ComposerStopTarget? target, out CancellationTokenSource run)
    {
        run = null!;
        if (target is null || ActiveThread?.ThreadId != target.ThreadId || target.Owner.IsCancellationRequested ||
            !_composerRunStops.TryRequest(target.ThreadId, target.Owner, ComposerStopOwner(target.ThreadId),
                isFinalizing: IsActiveThreadSettling)) return false;
        run = target.Owner;
        return true;
    }

    private void CompleteComposerStop(string threadId, CancellationTokenSource owner)
    {
        _composerRunStops.Complete(threadId, owner, ComposerStopOwner(threadId));
        NotifyComposerStopPresentation(threadId);
    }

    private void NotifyComposerStopPresentation(string? threadId = null)
    {
        if (threadId is not null && ActiveThread?.ThreadId != threadId) return;
        OnPropertyChanged(nameof(ActiveComposerStopTarget));
        OnPropertyChanged(nameof(IsActiveThreadStopping));
        OnPropertyChanged(nameof(CanRequestActiveRunStop));
        OnPropertyChanged(nameof(CanSendActiveFollowUp));
        OnPropertyChanged(nameof(CanQueueOrdinarySendWhileStopping));
        OnPropertyChanged(nameof(CanSendOrdinaryFollowUp));
        OnPropertyChanged(nameof(ActiveTurnStopLabel));
        OnPropertyChanged(nameof(CanSteer));
        NotifyQueueOnlyFollowUp();
    }
}
