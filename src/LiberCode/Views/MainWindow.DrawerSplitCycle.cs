using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    // The same chord in an ordinary single-pane drawer selects only an
    // existing session from its exact current menu's display order.
    private bool TryCycleOwnedDrawerSingleSession(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!OperatingSystem.IsLinux() || args.Handled ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            args.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt) ||
            args.PhysicalKey is not (PhysicalKey.BracketLeft or PhysicalKey.BracketRight) ||
            (args.ConsumedModifiers.GetValueOrDefault() & (KeyModifiers.Control | KeyModifiers.Alt)) != 0 ||
            WorkspaceShortcutKeys.IsAltGraphText(args) ||
            args.Source is not TerminalCanvas { Session: { } active } source ||
            !workspace.IsLocalShortcutUnclaimed(args) || workspace.Settings.MatchesPaletteShortcut(args) ||
            workspace.Settings.MatchesUsageOpenShortcut(args) || workspace.Settings.MatchesThreadPanelShortcut(args) ||
            workspace.Settings.MatchesAlternateNewConversationShortcut(args) ||
            workspace.Settings.ResolveThreadNavigationShortcut(args) != 0 ||
            !OwnsCanvas(active) || workspace.CaptureOwnedDrawerSessionMenu() is not { Sessions.Length: >= 2 } offer ||
            !ReferenceEquals(offer.Active, active)) return false;

        var index = Array.FindIndex(offer.Sessions, tab => ReferenceEquals(tab, active));
        if (index < 0) return false;
        var direction = args.PhysicalKey == PhysicalKey.BracketLeft ? -1 : 1;
        var target = offer.Sessions[(index + direction + offer.Sessions.Length) % offer.Sessions.Length];

        // Share the physical press latch with both split routes. Reserve it
        // before selection raises synchronous binding/focus notifications.
        if (!_heldInspectorSplitKeys.Add(args.PhysicalKey)) return true;
        var inputRevision = _terminalThreadNavigationInputRevision;
        var focusRevision = _drawerFocusRevision;
        CancelManualDrawerFocus();
        if (!workspace.TrySelectOwnedDrawerSession(offer, target, requestFocus: false))
        {
            _heldInspectorSplitKeys.Remove(args.PhysicalKey);
            return false;
        }

        // The same visual remains focused across ActiveTerminal binding.
        // Record the new exact focus owner without scheduling a later focus
        // attempt. If a reentrant input/owner/visual change retired it, leave
        // that newer state alone rather than restoring stale focus.
        if (inputRevision == _terminalThreadNavigationInputRevision && focusRevision == _drawerFocusRevision &&
            OwnsCanvas(target) &&
            workspace.CaptureOwnedDrawerSessionMenu() is { } current && ReferenceEquals(current.Active, target) &&
            ReferenceEquals(current.Project, offer.Project) && ReferenceEquals(current.Configuration, offer.Configuration) &&
            ReferenceEquals(current.Thread, offer.Thread) && current.Visit == offer.Visit &&
            current.Route.Matches(offer.Route) && current.Sessions.SequenceEqual(offer.Sessions) &&
            current.Scripts.SequenceEqual(offer.Scripts))
        {
            ++_drawerFocusRevision;
            _drawerFocusByThread[offer.Thread.ThreadId] = new(Target: new(target));
        }
        return true;

        bool OwnsCanvas(TerminalTab tab) =>
            ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
            ReferenceEquals(Terminal.DataContext, workspace) && ReferenceEquals(source.DataContext, workspace) &&
            WindowState != WindowState.Minimized && CanEnterDrawer(workspace, tab) &&
            workspace.IsTerminalSinglePane && workspace.SecondaryTerminal is null &&
            !workspace.IsTerminalSplitHorizontal && !workspace.IsTerminalSplitVertical &&
            !workspace.IsCitationCommentOpen && _conversationTitleEdit is null &&
            !OpenedPopups.Any(popup => popup.IsLightDismissEnabled) && AddPanelButton.Flyout?.IsOpen != true &&
            AppUpdatePill.Flyout?.IsOpen != true &&
            Terminal.FindControl<Button>("TerminalSessionMenuButton")?.Flyout?.IsOpen != true &&
            workspace.OwnsInspectorCycleTerminal(tab) &&
            ReferenceEquals(Terminal.FindControl<TerminalCanvas>("PrimaryTerminalCanvas"), source) &&
            ReferenceEquals(source.Session, tab) && ReferenceEquals(FocusManager?.GetFocusedElement(), source) &&
            source.IsFocused && source.IsAttachedToVisualTree() && source.IsEffectivelyVisible && source.IsEffectivelyEnabled &&
            source.Bounds.Width > 0 && source.Bounds.Height > 0 && source.ContextMenu?.IsOpen != true &&
            Terminal.IsVisualAncestorOf(source) && ReferenceEquals(TopLevel.GetTopLevel(source), this);
    }

    // A bottom split and the inspector use the same default key chord but
    // never substitute their visual surfaces, even when they share tab IDs.
    private bool TryCycleOwnedDrawerSplitFocus(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!OperatingSystem.IsLinux() || args.Handled ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            args.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt) ||
            args.PhysicalKey is not (PhysicalKey.BracketLeft or PhysicalKey.BracketRight) ||
            (args.ConsumedModifiers.GetValueOrDefault() & (KeyModifiers.Control | KeyModifiers.Alt)) != 0 ||
            WorkspaceShortcutKeys.IsAltGraphText(args) || !ReferenceEquals(_workspace, workspace) ||
            !ReferenceEquals(DataContext, workspace) || !ReferenceEquals(Terminal.DataContext, workspace) ||
            workspace.IsComposerMenuOpen || workspace.IsStaticPreview || workspace.IsImportedPreview ||
            (workspace.IsRightPanelOpen && workspace.IsInspectorTerminal) ||
            workspace.ActiveTerminal is not { } primary || workspace.SecondaryTerminal is not { } secondary ||
            ReferenceEquals(primary, secondary) || !CanEnterDrawer(workspace, primary) ||
            !workspace.OwnsInspectorCycleTerminal(primary) || !workspace.OwnsInspectorCycleTerminal(secondary) ||
            !workspace.IsLocalShortcutUnclaimed(args) ||
            args.Source is not TerminalCanvas { IsFocused: true } source ||
            !ReferenceEquals(FocusManager?.GetFocusedElement(), source)) return false;

        var isHorizontal = workspace.IsTerminalSplitHorizontalView;
        if (isHorizontal == workspace.IsTerminalSplitVerticalView) return false;
        var a = Terminal.FindControl<TerminalCanvas>(isHorizontal ? "HorizontalActiveTerminalCanvas" : "VerticalActiveTerminalCanvas");
        var b = Terminal.FindControl<TerminalCanvas>(isHorizontal ? "HorizontalSecondaryTerminalCanvas" : "VerticalSecondaryTerminalCanvas");
        if (a is null || b is null || !OwnsPane(a, primary) || !OwnsPane(b, secondary) ||
            (!ReferenceEquals(source, a) && !ReferenceEquals(source, b))) return false;

        // Both surface routes share the same physical press latch. A repeat
        // never switches the pane a second time, including after focus moves.
        if (_heldInspectorSplitKeys.Contains(args.PhysicalKey)) return true;
        var target = ReferenceEquals(source, a) ? b : a;
        if (!target.Focus(NavigationMethod.Tab)) return false;
        CancelManualDrawerFocus();
        _heldInspectorSplitKeys.Add(args.PhysicalKey);
        return true;

        bool OwnsPane(TerminalCanvas pane, TerminalTab tab) =>
            ReferenceEquals(pane.DataContext, workspace) && ReferenceEquals(pane.Session, tab) &&
            pane.IsAttachedToVisualTree() && pane.IsEffectivelyVisible && pane.IsEffectivelyEnabled &&
            pane.Bounds.Width > 0 && pane.Bounds.Height > 0 && pane.ContextMenu?.IsOpen != true &&
            Terminal.IsVisualAncestorOf(pane) && ReferenceEquals(TopLevel.GetTopLevel(pane), this);
    }
}
