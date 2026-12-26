using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal enum MainWindowZoomAction { In, Out, Reset }

public partial class MainWindow
{
    // Integer half-steps avoid accumulating floating point drift. The
    // workspace's native physical title bar stays at its original height.
    // Bound the first native slice to a small, readable density range.
    private const int MinimumWorkspaceZoom = -4, MaximumWorkspaceZoom = 2;
    private int _workspaceZoomHalfSteps;
    private double _workspaceZoomBaseMinWidth;
    private double _workspaceZoomBaseMinHeight;
    private double _workspaceZoomToolbarHeight;
    private Action? _refreshZoomCaptionSpace;
    internal double WorkspaceZoomLevel => _workspaceZoomHalfSteps / 2d;
    internal double WorkspaceZoomFactor => Math.Pow(1.2, WorkspaceZoomLevel);
    private double WorkspaceLayoutWidth => Bounds.Width / WorkspaceZoomFactor;
    private double WorkspaceLayoutHeight => Bounds.Height / WorkspaceZoomFactor;

    private void InitializeWorkspaceZoom()
    {
        _workspaceZoomBaseMinWidth = MinWidth;
        _workspaceZoomBaseMinHeight = MinHeight;
        _workspaceZoomToolbarHeight = PaneGrid.RowDefinitions[0].Height.Value;
    }

    internal bool TryApplyWorkspaceZoom(MainWindowZoomAction action)
    {
        if (_workspace is not { } workspace || !IsVisible || WindowState == WindowState.Minimized ||
            _sidebarResizeActive || _inspectorResizeActive || _terminalResizeActive ||
            workspace.IsOverlayOpen || workspace.IsAddProjectOpen || workspace.IsModelPickerOpen ||
            workspace.IsComposerMenuOpen || DeleteConversationOverlay.IsVisible || DetailsPopup.IsOpen ||
            _commandPalette is { IsVisible: true } || OpenedPopups.Any(popup => popup.IsLightDismissEnabled))
            return false;
        var next = action switch
        {
            MainWindowZoomAction.In => Math.Min(MaximumWorkspaceZoom, _workspaceZoomHalfSteps + 1),
            MainWindowZoomAction.Out => Math.Max(MinimumWorkspaceZoom, _workspaceZoomHalfSteps - 1),
            _ => 0
        };
        if (next == _workspaceZoomHalfSteps) return true;
        var factor = Math.Pow(1.2, next / 2d);
        var minimumWidth = _workspaceZoomBaseMinWidth * Math.Max(1, factor);
        var minimumHeight = _workspaceZoomBaseMinHeight * Math.Max(1, factor);
        // Do not auto-resize the user's window or hide a pane just to fit
        // a larger UI. Once enlarged, preserve its logical minimum on resize.
        if (Bounds.Width + .5 < minimumWidth || Bounds.Height + .5 < minimumHeight) return false;

        _workspaceZoomHalfSteps = next;
        MinWidth = minimumWidth;
        MinHeight = minimumHeight;
        WorkspaceZoomHost.LayoutTransform = new ScaleTransform(factor, factor);
        PaneGrid.RowDefinitions[0].Height = new GridLength(_workspaceZoomToolbarHeight / factor);
        _refreshZoomCaptionSpace?.Invoke();
        // Native control/VM instances stay mounted. Layout reflows in
        // workspace units; independent windows retain their own DPI/size.
        UpdatePaneLayout(workspace);
        return true;
    }

    private void ZoomMainInFromMenu(object? sender, EventArgs args) =>
        (Application.Current as App)?.ApplyMainWindowZoom(MainWindowZoomAction.In);
    private void ZoomMainOutFromMenu(object? sender, EventArgs args) =>
        (Application.Current as App)?.ApplyMainWindowZoom(MainWindowZoomAction.Out);
    private void ResetMainZoomFromMenu(object? sender, EventArgs args) =>
        (Application.Current as App)?.ApplyMainWindowZoom(MainWindowZoomAction.Reset);

    private bool TryHandleWorkspaceZoomShortcut(MainWindowViewModel workspace, KeyEventArgs args)
    {
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (!IsActive || workspace.IsSettingsOpen || workspace.IsOverlayOpen || workspace.IsModelPickerOpen ||
            args.Source is not InputElement { IsFocused: true } source ||
            !ReferenceEquals(FocusManager?.GetFocusedElement(), source) ||
            !ReferenceEquals(TopLevel.GetTopLevel(source), this) ||
            IsSidebarShortcutOwnedByTerminal(source) ||
            args.Key is Key.ImeProcessed or Key.DeadCharProcessed || WorkspaceShortcutKeys.IsAltGraphText(args) ||
            workspace.HasConfiguredProjectShortcut(args) || workspace.Settings.MatchesAlternateNewConversationShortcut(args) ||
            workspace.Settings.ResolveThreadNavigationShortcut(args) != 0 ||
            workspace.Settings.ResolvePickerShortcut(args, pickerOpen: false) is not null)
            return false;
        var input = source as TextBox ?? source.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
        if (input?.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }) == true)
            return false;
        MainWindowZoomAction? action = (args.Key, args.KeyModifiers) switch
        {
            (Key.OemMinus or Key.Subtract, var modifiers) when modifiers == primary => MainWindowZoomAction.Out,
            (Key.OemPlus or Key.Add, var modifiers) when modifiers == primary || modifiers == (primary | KeyModifiers.Shift) => MainWindowZoomAction.In,
            (Key.D0 or Key.NumPad0, var modifiers) when modifiers == primary => MainWindowZoomAction.Reset,
            _ => null
        };
        if (action is not { } change) return false;
        args.Handled = true;
        TryApplyWorkspaceZoom(change);
        return true;
    }
}
