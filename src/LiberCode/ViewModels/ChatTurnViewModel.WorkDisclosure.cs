using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private const int DeferredWorkRowsThreshold = 12;
    private int _workPreparationRevision;
    public bool IsPreparingWorkRows { get; private set; }

    internal int? BeginInteractiveWorkToggle(bool canDefer)
    {
        int? revision = null;
        if (canDefer && ShowWorkHeader && !IsWorkDisclosureOpen && !_hasPresentedWork &&
            _workRows.Count >= DeferredWorkRowsThreshold)
        {
            revision = ++_workPreparationRevision;
            IsPreparingWorkRows = true;
            OnPropertyChanged(nameof(IsPreparingWorkRows));
        }
        ToggleWork();
        return revision;
    }

    internal void FinishInteractiveWorkExpansion(int revision)
    {
        if (revision != _workPreparationRevision || !IsPreparingWorkRows || !IsWorkExpanded) return;
        _hasPresentedWork = true;
        CancelWorkPreparation();
    }

    private bool _hideSuccessfulTools;
    private string? _revealedActivityId;

    internal bool HideSuccessfulTools
    {
        get => _hideSuccessfulTools;
        set
        {
            if (_hideSuccessfulTools == value) return;
            _hideSuccessfulTools = value;
            _revealedActivityId = null;
            RebuildWorkRows(ProgressMessages);
        }
    }

    private bool HideTool(TurnActivityItem item) =>
        _hideSuccessfulTools && item.Id != _revealedActivityId &&
        item is
        {
            Lifecycle: TurnActivityLifecycle.Completed,
            Kind: ActivityKind.Command or ActivityKind.FileEdit or ActivityKind.ReadOrSearch or ActivityKind.Search or ActivityKind.Tool,
            CommandExitCode: null or 0, GeneratedImage: null, GeneratedImageSourceKey: null, Plan: null
        };

    internal void EnsureWorkExpandedForNavigation(string activityId)
    {
        // A citation can reveal its own target without changing the device preference.
        if (!TryRevealOwnedSettledTool(activityId) && _hideSuccessfulTools && _revealedActivityId != activityId)
        {
            _revealedActivityId = activityId;
            RebuildWorkRows(ProgressMessages);
        }
        IsWorkExpanded = true;
        if (IsPreparingWorkRows) FinishInteractiveWorkExpansion(_workPreparationRevision);
    }

    private void CancelWorkPreparation()
    {
        if (!IsPreparingWorkRows) return;
        _workPreparationRevision++;
        IsPreparingWorkRows = false;
        OnPropertyChanged(nameof(IsPreparingWorkRows));
        OnPropertyChanged(nameof(PresentedWorkRows));
    }
}
