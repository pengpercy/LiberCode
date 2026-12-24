using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    // A newer keyboard/pointer/text input or window deactivation retires a
    // waiting terminal navigation even when the same canvas keeps focus.
    private long _terminalThreadNavigationInputRevision;

    private bool TryNavigateFromOwnedPrimaryTerminal(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!OperatingSystem.IsLinux() || args.Handled ||
            args.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Shift) ||
            (args.ConsumedModifiers.GetValueOrDefault() & KeyModifiers.Control) != 0 ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            WorkspaceShortcutKeys.IsAltGraphText(args) ||
            args.PhysicalKey is not (PhysicalKey.BracketLeft or PhysicalKey.BracketRight) ||
            args.Source is not TerminalCanvas { Session: { } tab } canvas ||
            tab.InteractiveRoute is not { Host: null } route ||
            workspace.ActiveThread?.ThreadId is not { } sourceId)
            return false;

        var owner = workspace.CaptureInspectorTerminalFocusOwner();
        var focusRevision = _drawerFocusRevision;
        var inputRevision = _terminalThreadNavigationInputRevision;
        var direction = args.PhysicalKey == PhysicalKey.BracketLeft ? -1 : 1;
        if (!OwnsSource() || Adjacent() is not { ThreadId: { } destination } target) return false;

        // Use the ordinary owned sidebar entry and its existing draft-flush
        // transaction. The captured key can never start/replace a terminal,
        // and a later input, focus, route or neighbor change cancels its intent.
        _ = workspace.NavigateSidebarTargetAsync(target, fromKeyboard: true, stillAvailable: () =>
            OwnsSource() && Adjacent() is { ThreadId: { } currentDestination } && currentDestination == destination);
        return true;

        bool OwnsSource()
        {
            if (!ReferenceEquals(_workspace, workspace) || !ReferenceEquals(DataContext, workspace) ||
                !ReferenceEquals(Terminal.DataContext, workspace) || !ReferenceEquals(Sidebar.DataContext, workspace) ||
                _drawerFocusRevision != focusRevision || _terminalThreadNavigationInputRevision != inputRevision ||
                !CanEnterDrawer(workspace, tab) || workspace.IsStaticPreview || workspace.IsImportedPreview ||
                workspace.IsViewingNativeAgent || !workspace.IsTerminalSinglePane || workspace.SecondaryTerminal is not null ||
                workspace.IsComposerMenuOpen || workspace.IsSearchingThreads || Sidebar.IsSearchFocused ||
                !Sidebar.IsEffectivelyVisible || _sidebarResizeActive || workspace.IsEditingQueuedPrompt ||
                workspace.IsBrowsingComposerHistory || workspace.IsCitationCommentOpen || _conversationTitleEdit is not null ||
                OpenedPopups.Any(popup => popup.IsLightDismissEnabled) || AddPanelButton.Flyout?.IsOpen == true ||
                AppUpdatePill.Flyout?.IsOpen == true ||
                !ReferenceEquals(workspace.ActiveTerminal, tab) || !ReferenceEquals(canvas.Session, tab) ||
                !ReferenceEquals(tab.InteractiveRoute, route) ||
                !ReferenceEquals(Terminal.FindControl<TerminalCanvas>("PrimaryTerminalCanvas"), canvas) ||
                !canvas.IsAttachedToVisualTree() || !canvas.IsEffectivelyVisible || !canvas.IsEffectivelyEnabled ||
                canvas.Bounds.Width <= 0 || canvas.Bounds.Height <= 0 || !canvas.IsFocused ||
                !ReferenceEquals(FocusManager?.GetFocusedElement(), canvas) ||
                workspace.ActiveThread?.ThreadId != sourceId || !workspace.OwnsInspectorCycleTerminal(tab) ||
                !workspace.IsLocalShortcutUnclaimed(args) || workspace.Settings.MatchesPaletteShortcut(args) ||
                workspace.Settings.MatchesUsageOpenShortcut(args) || workspace.Settings.MatchesThreadPanelShortcut(args) ||
                workspace.Settings.MatchesAlternateNewConversationShortcut(args) ||
                workspace.Settings.ResolveThreadNavigationShortcut(args) != 0)
                return false;
            var current = workspace.CaptureInspectorTerminalFocusOwner();
            return current.Visit == owner.Visit && owner.Route.Matches(current.Route) && route.Matches(current.Route);
        }

        MainWindowViewModel.SidebarNavigationTarget? Adjacent()
        {
            // Inspect immediate *presented* order first. Filtering prior to
            // taking the neighbor would jump across drafts, side rows or
            // unavailable targets which this limited terminal shortcut cannot own.
            var rows = workspace.VisibleSidebarNavigation();
            var index = workspace.CurrentSidebarNavigationIndex(rows);
            var neighbor = index + direction;
            if (index < 0 || neighbor < 0 || neighbor >= rows.Length ||
                rows[index].ThreadId != sourceId || rows[neighbor] is not { ThreadId: { } targetId, Draft: null } ||
                targetId == sourceId) return null;
            var eligible = workspace.VisibleOrderableThreadNavigation();
            if (eligible.Count(item => item.ThreadId == sourceId) != 1 ||
                eligible.Count(item => item.ThreadId == targetId) != 1 ||
                !HasRenderedRow(sourceId) || !HasRenderedRow(targetId)) return null;
            return rows[neighbor];
        }

        bool HasRenderedRow(string threadId) => Sidebar.GetVisualDescendants().OfType<Button>().Count(button =>
            button.Classes.Contains("threadRow") && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            button.IsAttachedToVisualTree() && button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == threadId) == 1;
    }
}
