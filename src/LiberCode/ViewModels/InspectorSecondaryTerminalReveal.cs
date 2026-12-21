using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record RetainedInspectorSplit(TerminalTab Primary, TerminalTab Secondary,
        bool Horizontal, ProjectActionRoute Route, long Visit);

    private RetainedInspectorSplit? _retainedInspectorSplit;
    internal bool IsSelectingRetainedInspectorSplit { get; private set; }
    internal event Action<RetainedInspectorSplit>? InspectorSecondaryFocusRequested;

    private void ObserveRetainedInspectorSplit()
    {
        if (_retainedInspectorSplit is { } saved && !OwnsInspectorSplitSeats(saved))
            _retainedInspectorSplit = null;
        if (_retainedInspectorSplit is not null || !IsRightPanelOpen || !IsInspectorTerminal ||
            ActiveTerminal is not { } primary || SecondaryTerminal is not { } secondary ||
            IsTerminalSplitHorizontal == IsTerminalSplitVertical) return;
        var (route, visit) = CaptureInspectorTerminalFocusOwner();
        var split = new RetainedInspectorSplit(primary, secondary, IsTerminalSplitHorizontal, route, visit);
        if (OwnsInspectorSplitSeats(split)) _retainedInspectorSplit = split;
    }

    private bool OwnsInspectorSplitSeats(RetainedInspectorSplit split)
    {
        var (route, visit) = CaptureInspectorTerminalFocusOwner();
        return visit == split.Visit && split.Route.Matches(route) &&
            ReferenceEquals(ActiveTerminal, split.Primary) && ReferenceEquals(SecondaryTerminal, split.Secondary) &&
            !ReferenceEquals(split.Primary, split.Secondary) && IsTerminalSplitHorizontal == split.Horizontal &&
            IsTerminalSplitVertical != split.Horizontal &&
            ActiveThread is { ImportedConversation: null, ForkedFrom: null } thread &&
            _delegations.FindByChild(thread.ThreadId) is null &&
            split.Primary.CanBecomeOwnedDrawerExitSuccessor && split.Secondary.CanBecomeOwnedDrawerExitSuccessor &&
            OwnsInspectorCycleTerminal(split.Primary) && OwnsInspectorCycleTerminal(split.Secondary);
    }

    internal bool CanRevealRetainedInspectorSplit(RetainedInspectorSplit split) =>
        ReferenceEquals(_retainedInspectorSplit, split) && !IsTerminalOpen &&
        !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen && !IsComposerMenuOpen &&
        !HasProviderQuestion && !HasPendingPreviewAction && OwnsInspectorSplitSeats(split);

    internal RetainedInspectorSplit? CaptureRetainedInspectorSplit() =>
        _retainedInspectorSplit is { } split && CanRevealRetainedInspectorSplit(split) ? split : null;

    internal async Task RevealRetainedInspectorSplitAsync(RetainedInspectorSplit split)
    {
        if (!CanRevealRetainedInspectorSplit(split)) return;
        if (!await SelectInspectorTabFromUserAsync("Terminal", stillAvailable: () => CanRevealRetainedInspectorSplit(split),
                retainedSplit: split) ||
            !CanRevealRetainedInspectorSplit(split) || !IsRightPanelOpen || !IsInspectorTerminal) return;
        InspectorSecondaryFocusRequested?.Invoke(split);
    }

    partial void OnSecondaryTerminalChanged(TerminalTab? value) => ObserveRetainedInspectorSplit();
    partial void OnIsTerminalSplitHorizontalChanged(bool value) => ObserveRetainedInspectorSplit();
    partial void OnIsTerminalSplitVerticalChanged(bool value) => ObserveRetainedInspectorSplit();
}
