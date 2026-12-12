using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private void WireInspectorAddMenuKeys()
    {
        if (AddPanelButton.Flyout is not Flyout { Content: StackPanel menu } flyout) return;
        menu.AddHandler(KeyDownEvent, (sender, args) =>
        {
            if (args.Handled || !flyout.IsOpen || _workspace is not { } workspace ||
                !CanUseInspectorAddShortcut(workspace, args)) return;

            if (WorkspaceShortcutKeys.MatchesPrimary(args, "t"))
            {
                // The flyout already owns focus. Do not hide/reopen it or
                // refocus a different item on key-repeat.
                args.Handled = true;
                return;
            }

            if (args.Key != Key.F || args.KeyModifiers != KeyModifiers.None) return;
            if (menu.Children.OfType<Button>().FirstOrDefault(button => button is
                { Tag: "Files", IsEffectivelyVisible: true, IsEffectivelyEnabled: true }) is not { } files) return;
            args.Handled = true;
            // Use the same draft flush and owner check as a real menu click.
            OpenInspectorPanelFromMenu(files, args);
        }, RoutingStrategies.Tunnel);
        flyout.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!flyout.IsOpen || _workspace is not { IsRightPanelOpen: true } ||
                menu.Children.OfType<Button>().Any(button => button.IsKeyboardFocusWithin)) return;
            menu.Children.OfType<Button>().FirstOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled)?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private bool TryHandleInspectorAddShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!WorkspaceShortcutKeys.MatchesPrimary(args, "t") ||
            !CanUseInspectorAddShortcut(workspace, args) ||
            AddPanelButton.Flyout is not Flyout flyout)
            return false;

        if (!flyout.IsOpen) flyout.ShowAt(AddPanelButton);
        args.Handled = true;
        return true;
    }

    private bool CanUseInspectorAddShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        if (!workspace.IsRightPanelOpen || workspace.IsOverlayOpen || workspace.IsModelPickerOpen ||
            workspace.IsSettingsOpen || DeleteConversationOverlay.IsVisible || !AddPanelButton.IsEffectivelyVisible ||
            !AddPanelButton.IsEffectivelyEnabled || args.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
            IsSidebarShortcutOwnedByTerminal(args.Source as Visual))
            return false;

        var visual = args.Source as Visual;
        var editor = visual as TextBox ?? visual?.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        return editor?.GetVisualDescendants().OfType<TextPresenter>().Any(
            presenter => presenter.PreeditText is { Length: > 0 }) != true;
    }
}
