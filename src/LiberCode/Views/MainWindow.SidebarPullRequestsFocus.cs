using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private Action? _cancelSidebarPullRequestsFocus;
    private bool _sidebarPullRequestsEnterHeld;

    private void WireSidebarPullRequestsFocus()
    {
        AddHandler(KeyDownEvent, EnterSidebarPullRequestsFromKeyboard, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == Key.Enter) _sidebarPullRequestsEnterHeld = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => _cancelSidebarPullRequestsFocus?.Invoke(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, (_, _) => _cancelSidebarPullRequestsFocus?.Invoke(),
            RoutingStrategies.Tunnel, handledEventsToo: true);
        DataContextChanged += (_, _) => _cancelSidebarPullRequestsFocus?.Invoke();
        Closed += (_, _) => _cancelSidebarPullRequestsFocus?.Invoke();
        Deactivated += (_, _) =>
        {
            _sidebarPullRequestsEnterHeld = false;
            _cancelSidebarPullRequestsFocus?.Invoke();
        };
    }

    private async void EnterSidebarPullRequestsFromKeyboard(object? sender, KeyEventArgs args)
    {
        var candidate = Sidebar.FindControl<Button>("SidebarPullRequestsButton");
        if (args.Handled || args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None ||
            candidate is not { IsFocused: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } entry ||
            !ReferenceEquals(args.Source, entry) || !ReferenceEquals(FocusManager?.GetFocusedElement(), entry) ||
            _workspace is not { } workspace || !WindowAvailable(workspace))
        {
            _cancelSidebarPullRequestsFocus?.Invoke();
            return;
        }

        args.Handled = true;
        if (_sidebarPullRequestsEnterHeld) return;
        _sidebarPullRequestsEnterHeld = true;
        _cancelSidebarPullRequestsFocus?.Invoke();
        var owner = workspace.CaptureInspectorTerminalFocusOwner();
        var opened = false;
        IDisposable? deadline = null;
        Action ownedCancellation = static () => { };
        ownedCancellation = Cancel;
        _cancelSidebarPullRequestsFocus = ownedCancellation;
        LayoutUpdated += TryFocus;
        workspace.PropertyChanged += OnWorkspaceChanged;
        deadline = DispatcherTimer.RunOnce(Cancel, TimeSpan.FromSeconds(2));

        try
        {
            var navigated = await workspace.SelectInspectorTabFromUserAsync("PR", keyboardPullRequestList: true, stillAvailable: OwnsRequest);
            if (!navigated || !OwnsRequest() || !workspace.IsRightPanelOpen || !workspace.IsPullRequestTab || !workspace.IsPullRequestListVisible)
            {
                Cancel();
                return;
            }
            opened = true;
            Dispatcher.UIThread.Post(() => TryFocus(null, EventArgs.Empty), DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException) { Cancel(); }

        bool OwnsRequest()
        {
            if (_cancelSidebarPullRequestsFocus != ownedCancellation || !WindowAvailable(workspace) ||
                !ReferenceEquals(FocusManager?.GetFocusedElement(), entry) || !entry.IsEffectivelyVisible || !entry.IsEffectivelyEnabled)
                return false;

            var current = workspace.CaptureInspectorTerminalFocusOwner();
            return current.Visit == owner.Visit && owner.Route.Matches(current.Route);
        }

        void Cancel()
        {
            if (_cancelSidebarPullRequestsFocus != ownedCancellation) return;
            _cancelSidebarPullRequestsFocus = null;
            deadline?.Dispose();
            LayoutUpdated -= TryFocus;
            workspace.PropertyChanged -= OnWorkspaceChanged;
        }

        void OnWorkspaceChanged(object? _, PropertyChangedEventArgs change)
        {
            if (!OwnsRequest() || opened && (!workspace.IsRightPanelOpen || !workspace.IsPullRequestTab || !workspace.IsPullRequestListVisible))
                Cancel();
        }

        void TryFocus(object? _, EventArgs e)
        {
            if (!opened) return;
            if (!OwnsRequest() || !workspace.IsRightPanelOpen || !workspace.IsPullRequestTab || !workspace.IsPullRequestListVisible)
            {
                Cancel();
                return;
            }
            // A clipped or not-yet-laid-out panel is not an available target.
            if (Inspector.Bounds.Width > 0 && Inspector.Bounds.Height > 0 &&
                Inspector.FindControl<TextBox>("PrListQuery") is
                    { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } query &&
                query.Bounds.Width > 0 && query.Bounds.Height > 0 && query.Focus(NavigationMethod.Directional))
                Cancel();
        }
    }

    private bool WindowAvailable(MainWindowViewModel workspace) =>
        ReferenceEquals(_workspace, workspace) && IsActive && IsVisible && workspace.IsSidebarOpen &&
        !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
        !workspace.IsComposerMenuOpen && !DetailsPopup.IsOpen && !DeleteConversationOverlay.IsVisible && _conversationTitleEdit is null &&
        _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);
}
