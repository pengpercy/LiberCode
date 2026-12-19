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
            else if (wasActive && SecondaryTerminal is null && isCurrentOwner && IsTerminalOpen &&
                     !(IsRightPanelOpen && IsInspectorTerminal))
            {
                // Choose before removing the exiting row: the ordinary close
                // fallback intentionally has a different ordering policy.
                ActiveTerminal = FindOwnedDrawerExitSuccessor(terminal, owner);
            }
            RemoveActionTerminal(terminal); // Exact tab reference, never a reused ID or the current close command.
            if (!wasActive && !wasSecondary) return;
            if (isCurrentOwner && ActiveTerminal is null && SecondaryTerminal is null)
                IsTerminalOpen = false;
            RefreshInspectorTabs();
        });
    }

    private TerminalTab? FindOwnedDrawerExitSuccessor(TerminalTab exiting, ProjectActionRoute owner)
    {
        var index = Terminals.IndexOf(exiting);
        for (var previous = index - 1; previous >= 0; previous--)
            if (IsEligible(Terminals[previous])) return Terminals[previous];
        for (var next = index + 1; index >= 0 && next < Terminals.Count; next++)
            if (IsEligible(Terminals[next])) return Terminals[next];
        return null;

        bool IsEligible(TerminalTab candidate) =>
            candidate is { InteractiveRoute: { Host: null } route, RemoteHost: null, LifecycleRoute: null,
                WorkingDirectory.Length: > 0, KeepCompletedInspectorTranscript: false } &&
            route.Matches(owner) && ProjectWorkspace.PathComparer.Equals(candidate.WorkingDirectory, owner.Checkout) &&
            candidate.CanBecomeOwnedDrawerExitSuccessor;
    }
}
