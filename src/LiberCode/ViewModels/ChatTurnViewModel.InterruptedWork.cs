using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private bool _hasLaterStartedTurn;
    private IReadOnlyList<object> _workRowsOutsideInterruptedFold = [];

    private bool IsDirectUserRun => !IsReadOnlyConversation && !Record.IsInherited && HasUserBubble &&
        Record.Execution is { IsAgentWake: false, DeliveryRunId: null, SenderThreadId: null,
            ScheduledPrompt: null, UsageLimitRecoveryOf: null };

    internal string? StartedSuccessorRunId => IsDirectUserRun && Record.Execution is { Started: true } run
        ? run.Status switch
        {
            ThreadStatus.Running or ThreadStatus.Waiting when IsLive => run.ApplicationRunId ?? Record.TurnId,
            ThreadStatus.Completed when !IsLive => run.ApplicationRunId,
            _ => null
        } : null;

    internal string? InterruptedWorkRunId => !IsLive && IsDirectUserRun &&
        Record.Execution is { Started: true, Status: ThreadStatus.Interrupted } run ? run.ApplicationRunId : null;

    private bool HasInterruptedWorkFold => _hasLaterStartedTurn && _workRowsOutsideInterruptedFold.Count < _workRows.Count;
    private bool IsInterruptedWorkFoldClosed => HasInterruptedWorkFold && !IsWorkDisclosureOpen;

    public string WorkDisclosureLabel
    {
        get
        {
            if (!HasInterruptedWorkFold) return WorkedDuration;
            var userStopped = !string.IsNullOrWhiteSpace(Record.Execution?.CodexUserStoppedNativeTurnId);
            if (Record.WorkLog?.ActivityDurationMilliseconds is long duration && duration >= 0)
                return TimelineWorkText.Format(userStopped ? "你在 {0} 后停止了运行" : "运行在 {0} 后中断", TimelineWorkText.Duration(duration));
            return UiText.T(userStopped ? "你停止了运行" : "运行已中断");
        }
    }

    internal void SetLaterStartedTurnForInterruptedWork(bool value)
    {
        if (_hasLaterStartedTurn == value) return;
        _hasLaterStartedTurn = value;
        RefreshInterruptedWorkRows();
        if (HasInterruptedWorkFold && !IsWorkDisclosureOpen &&
            _workRows.Any(row => row is TurnActivityGroupViewModel { IsExpanded: true } or TurnActivityViewModel { IsExpanded: true }))
            IsWorkExpanded = true;
        OnPropertyChanged(nameof(WorkDisclosureLabel));
        OnPropertyChanged(nameof(ShowWorkHeader));
        OnPropertyChanged(nameof(ShowWorkDetails));
        OnPropertyChanged(nameof(ShowWorkRowsDisclosure));
        OnPropertyChanged(nameof(PresentedWorkRows));
        OnPropertyChanged(nameof(ShowWorkImages));
        NotifyCollapsedLatestCompaction();
    }

    private void RefreshInterruptedWorkRows()
    {
        // Ordinary prose, user steers, plan decisions, compaction and terminal
        // status aren't tool detail and must stay where they were.
        _workRowsOutsideInterruptedFold = !_hasLaterStartedTurn ? [] : _workRows.Where(row => row switch
        {
            TurnActivityGroupViewModel => false,
            TurnActivityViewModel activity =>
                activity.IsProviderPlan || (_compactionIds?.ContainsKey(activity.Item.Id) ?? false),
            _ => true
        }).ToArray();
    }
}

public sealed partial class MainWindowViewModel
{
    internal bool OwnsLocalInterruptedWorkPresentation => !IsImportedPreview && !IsOrchestrationClosing &&
        ActiveThread is not null && CurrentProject?.IsRemote != true;
}
