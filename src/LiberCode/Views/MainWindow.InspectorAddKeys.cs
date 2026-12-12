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
    private (MainWindowViewModel Workspace, string Context, long Visit)? _addTypingOwner;

    private void WireInspectorAddMenuKeys()
    {
        if (AddPanelButton.Flyout is not Flyout { Content: StackPanel menu } flyout) return;
        flyout.Closed += (_, _) => _addTypingOwner = null;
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

            if (args.Key != Key.F || args.KeyModifiers != KeyModifiers.None)
            {
                if (_addTypingOwner is not { } owner || !menu.IsKeyboardFocusWithin ||
                    args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
                    args.Key is < Key.A or > Key.Z || args.KeySymbol is not [var symbol] || !char.IsAsciiLetter(symbol) ||
                    RightPanelTabs.ClassifyLauncherKey(true, args.Key, KeyModifiers.None, args.KeySymbol) is not null ||
                    !StillOwnsDraft()) return;

                // A popup has its own focus scope. Hand focus back before TextInput,
                // never manufacture text from a physical key or replay a keystroke.
                flyout.Hide();
                if (StillOwnsDraft()) ChatComposer.TryFocusEditorForTimelineTyping();
                return;

                bool StillOwnsDraft() => ReferenceEquals(_workspace, owner.Workspace) &&
                    workspace.ComposerContextId == owner.Context && workspace.ComposerDraftVisit == owner.Visit &&
                    CanReturnToComposer(workspace);
            }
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

        if (!flyout.IsOpen)
        {
            _addTypingOwner = args.Source is TextBox { Name: "MessageInput", IsFocused: true, IsReadOnly: false } editor &&
                ChatComposer.IsVisualAncestorOf(editor) && workspace.ComposerContextId is { } context &&
                CanReturnToComposer(workspace) ? (workspace, context, workspace.ComposerDraftVisit) : null;
            flyout.ShowAt(AddPanelButton);
        }
        args.Handled = true;
        return true;
    }

    private static bool CanReturnToComposer(MainWindowViewModel workspace) =>
        workspace.CanWriteMainConversation && !workspace.IsEditingQueuedPrompt && !workspace.IsBrowsingComposerHistory &&
        !workspace.IsThreadFindOpen && !workspace.HasProviderQuestion && !workspace.HasPendingPreviewAction;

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
