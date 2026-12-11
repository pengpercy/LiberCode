using Avalonia.Threading;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // The default local conversation drawer is transient, unlike explicitly
    // created tabs, diagnostic lifecycle transcripts, SSH, or scratch shells.
    private void TrackOwnedDrawerTerminalExit(TerminalTab terminal)
    {
        if (terminal is not { InteractiveRoute: { ThreadId.Length: > 0, Host: null } owner, LifecycleRoute: null, RemoteHost: null } ||
            !terminal.TryTrackOwnedDrawerExit()) return;
        _ = ObserveOwnedDrawerExitAsync(terminal, owner);
    }

    private async Task ObserveOwnedDrawerExitAsync(TerminalTab terminal, ProjectActionRoute owner)
    {
        if (await terminal.NaturalExit.ConfigureAwait(false) is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_hostLifetime.IsCancellationRequested || terminal.KeepCompletedInspectorTranscript ||
                terminal.InteractiveRoute != owner || !Terminals.Contains(terminal))
                return;
            var isCurrentOwner = owner.Matches(CurrentInteractiveTerminalRoute());
            if (isCurrentOwner && IsRightPanelOpen && IsInspectorTerminal && !IsTerminalOpen)
                return; // An explicitly moved session can retain its inspector transcript.
            var wasActive = ReferenceEquals(ActiveTerminal, terminal);
            var wasSecondary = ReferenceEquals(SecondaryTerminal, terminal);
            if (wasSecondary)
            {
                SecondaryTerminal = null;
                IsTerminalSplitHorizontal = false;
                IsTerminalSplitVertical = false;
            }
            else if (wasActive && SecondaryTerminal is { } remaining && CanShowActionTerminal(remaining))
            {
                ActiveTerminal = remaining;
                SecondaryTerminal = null;
                IsTerminalSplitHorizontal = false;
                IsTerminalSplitVertical = false;
            }
            RemoveActionTerminal(terminal); // Exact tab reference, never a reused ID or the current close command.
            if (!wasActive && !wasSecondary) return;
            if (isCurrentOwner && ActiveTerminal is null && SecondaryTerminal is null)
                IsTerminalOpen = false;
            RefreshInspectorTabs();
        });
    }
}
