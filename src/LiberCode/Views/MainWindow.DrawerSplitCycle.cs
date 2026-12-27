using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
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
