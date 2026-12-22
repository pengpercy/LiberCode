using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    internal bool TryCycleInspectorSplitFocus(MainWindowViewModel workspace, KeyEventArgs args,
        HashSet<PhysicalKey> heldKeys)
    {
        if (!OperatingSystem.IsLinux() || args.Handled ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            args.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt) ||
            args.PhysicalKey is not (PhysicalKey.BracketLeft or PhysicalKey.BracketRight) ||
            WorkspaceShortcutKeys.IsAltGraphText(args) || !ReferenceEquals(_workspace, workspace) ||
            !ReferenceEquals(DataContext, workspace) || !workspace.IsRightPanelOpen || !workspace.IsInspectorTerminal ||
            workspace.IsOverlayOpen || workspace.IsSettingsOpen || workspace.IsModelPickerOpen ||
            workspace.IsComposerMenuOpen || workspace.IsThreadFindOpen || workspace.HasProviderQuestion ||
            (!workspace.IsTerminalSplitHorizontalView && !workspace.IsTerminalSplitVerticalView) ||
            !InspectorTerminalView.IsEffectivelyVisible || !InspectorTerminalView.IsEffectivelyEnabled ||
            TopLevel.GetTopLevel(this) is not Window host ||
            args.Source is not TerminalCanvas { IsFocused: true } source ||
            !InspectorTerminalView.IsVisualAncestorOf(source) ||
            workspace.ActiveTerminal is not { } primaryTab || workspace.SecondaryTerminal is not { } secondaryTab ||
            ReferenceEquals(primaryTab, secondaryTab) ||
            !workspace.OwnsInspectorCycleTerminal(primaryTab) || !workspace.OwnsInspectorCycleTerminal(secondaryTab) ||
            !workspace.IsLocalShortcutUnclaimed(args))
            return false;

        var panes = InspectorTerminalView.GetVisualDescendants().OfType<TerminalCanvas>().Where(pane =>
            pane.IsEffectivelyVisible && pane.IsEffectivelyEnabled && pane.Bounds.Width > 0 && pane.Bounds.Height > 0 &&
            ReferenceEquals(TopLevel.GetTopLevel(pane), host)).ToArray();
        if (panes.Length != 2 || !panes.Contains(source)) return false;
        var primary = panes.FirstOrDefault(pane => ReferenceEquals(pane.Session, primaryTab));
        var secondary = panes.FirstOrDefault(pane => ReferenceEquals(pane.Session, secondaryTab));
        if (primary is null || secondary is null) return false;

        if (heldKeys.Contains(args.PhysicalKey)) return true;
        var target = ReferenceEquals(source, primary) ? secondary : primary;
        if (!target.Focus(NavigationMethod.Tab)) return false;
        CancelInspectorTerminalFocus();
        heldKeys.Add(args.PhysicalKey);
        return true;
    }
}
