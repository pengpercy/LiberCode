using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record OwnedDrawerSessionMenu(ProjectOption Project, ProjectConfiguration Configuration,
        ThreadRecord Thread, ProjectActionRoute Route, long Visit, TerminalTab? Active,
        TerminalTab[] Sessions, ScopedProjectAction[] Scripts);

    // Only the ordinary local conversation at its registered project root.
    // The existing inspector, split, lifecycle, remote and scratch routes
    // retain their own controls and do not acquire this menu's authority.
    internal OwnedDrawerSessionMenu? CaptureOwnedDrawerSessionMenu()
    {
        if (IsStaticPreview || IsImportedPreview || IsScheduledWorker || IsOrchestrationClosing ||
            !IsTerminalOpen || (IsRightPanelOpen && IsInspectorTerminal) || SecondaryTerminal is not null ||
            IsOverlayOpen || IsSettingsOpen || IsModelPickerOpen || IsComposerMenuOpen ||
            HasProviderQuestion || HasPendingPreviewAction || IsViewingNativeAgent || IsSearchingThreads ||
            IsThreadFindOpen || IsEditingQueuedPrompt || IsBrowsingComposerHistory ||
            CurrentProject is not { IsArchived: false, IsRemote: false } project ||
            ActiveThread is not { } thread || LocalThreadVisit(thread) is not { } local)
            return null;
        var route = CurrentInteractiveTerminalRoute();
        if (route.Host is not null || route.ThreadId != local.ThreadId || route.ProjectId != local.ProjectId ||
            !ProjectWorkspace.PathComparer.Equals(route.Checkout, local.Location) ||
            !ProjectWorkspace.PathComparer.Equals(route.Checkout, project.Location))
            return null;
        var sessions = Terminals.Where(IsEligible).Take(65)
            .OrderBy(tab => tab.DisplayNumber).ToArray();
        if (sessions.Length > 64 ||
            sessions.Any(tab => Terminals.Count(other => string.Equals(other.Id, tab.Id, StringComparison.Ordinal)) != 1) ||
            sessions.Select(tab => tab.DisplayNumber).Distinct().Count() != sessions.Length ||
            ActiveTerminal is { } active && !sessions.Any(tab => ReferenceEquals(tab, active)))
            return null;
        var scriptRoute = CurrentProjectActionRoute(project);
        if (!scriptRoute.Matches(route)) return null;
        var scripts = CurrentProjectActions.Take(65).ToArray();
        if (scripts.Length > 64 || scripts.Any(script => !ReferenceEquals(script.Project, project) ||
            script.Route is not { } offered || !offered.Matches(route) ||
            string.IsNullOrWhiteSpace(script.Action.Id) || string.IsNullOrWhiteSpace(script.Name)) ||
            scripts.Select(script => script.Action.Id).Distinct(StringComparer.Ordinal).Count() != scripts.Length)
            return null;
        return new(project, project.Configuration, thread, route, ComposerDraftVisit, ActiveTerminal, sessions, scripts);

        bool IsEligible(TerminalTab tab) =>
            tab is { LifecycleRoute: null, RemoteHost: null, InteractiveRoute: { Host: null } owner,
                WorkingDirectory.Length: > 0, KeepCompletedInspectorTranscript: false, DisplayNumber: > 0 } &&
            owner.Matches(route) && ProjectWorkspace.PathComparer.Equals(tab.WorkingDirectory, route.Checkout) &&
            tab.CanBecomeOwnedDrawerExitSuccessor;
    }

    internal bool OwnsDrawerSessionMenu(OwnedDrawerSessionMenu offer) =>
        CaptureOwnedDrawerSessionMenu() is { } current &&
        ReferenceEquals(current.Project, offer.Project) && ReferenceEquals(current.Configuration, offer.Configuration) &&
        ReferenceEquals(current.Thread, offer.Thread) && current.Route.Matches(offer.Route) && current.Visit == offer.Visit &&
        ReferenceEquals(current.Active, offer.Active) && current.Sessions.SequenceEqual(offer.Sessions) &&
        current.Scripts.SequenceEqual(offer.Scripts);

    internal void SelectOwnedDrawerSession(OwnedDrawerSessionMenu offer, TerminalTab tab) =>
        TrySelectOwnedDrawerSession(offer, tab, requestFocus: true);

    // A keyboard gesture already owns the mounted single canvas and does not
    // request the menu's deferred focus. True means the offer was consumed,
    // even if synchronous selection notifications subsequently retired it.
    internal bool TrySelectOwnedDrawerSession(OwnedDrawerSessionMenu offer, TerminalTab tab, bool requestFocus)
    {
        if (!OwnsDrawerSessionMenu(offer) || !offer.Sessions.Any(choice => ReferenceEquals(choice, tab))) return false;
        SelectTerminalCommand.Execute(tab);
        if (requestFocus && ReferenceEquals(ActiveTerminal, tab)) DrawerFocusRequested?.Invoke(tab);
        return true;
    }

    internal void AddOwnedDrawerSession(OwnedDrawerSessionMenu offer)
    {
        if (OwnsDrawerSessionMenu(offer)) AddTerminalCommand.Execute(null);
    }

    internal void RunOwnedDrawerSessionScript(OwnedDrawerSessionMenu offer, ScopedProjectAction script)
    {
        if (!OwnsDrawerSessionMenu(offer) || !offer.Scripts.Any(item => ReferenceEquals(item, script))) return;
        // The same explicitly selected configured script command and route
        // guard as Details. A menu opening never executes or prepares a script.
        RunCurrentProjectActionCommand.Execute(script);
    }
}
