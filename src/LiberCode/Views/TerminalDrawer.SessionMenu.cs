using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class TerminalDrawer
{
    private sealed record DrawerSessionPopup(Flyout Flyout, StackPanel List, MainWindow Owner,
        MainWindowViewModel Workspace, MainWindowViewModel.OwnedDrawerSessionMenu Offer);
    private MainWindowViewModel? _drawerMenuWorkspace;
    private DrawerSessionPopup? _drawerSessionPopup;

    private void BindTerminalSessionMenu()
    {
        DataContextChanged += (_, _) => ConnectTerminalSessionMenu();
        AttachedToVisualTree += (_, _) => ConnectTerminalSessionMenu();
        DetachedFromVisualTree += (_, _) => DisconnectTerminalSessionMenu();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty && !IsEffectivelyVisible) RetireDrawerSessionPopup();
        };
    }

    private void ConnectTerminalSessionMenu()
    {
        DisconnectTerminalSessionMenu();
        if (this.IsAttachedToVisualTree() && DataContext is MainWindowViewModel workspace)
        {
            _drawerMenuWorkspace = workspace;
            workspace.PropertyChanged += DrawerMenuWorkspaceChanged;
            workspace.Terminals.CollectionChanged += DrawerMenuTabsChanged;
        }
        RefreshTerminalSessionMenu();
    }

    private void DisconnectTerminalSessionMenu()
    {
        RetireDrawerSessionPopup();
        if (_drawerMenuWorkspace is { } workspace)
        {
            workspace.PropertyChanged -= DrawerMenuWorkspaceChanged;
            workspace.Terminals.CollectionChanged -= DrawerMenuTabsChanged;
        }
        _drawerMenuWorkspace = null;
        RefreshTerminalSessionMenu();
    }

    private void DrawerMenuWorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_drawerSessionPopup is { } popup && !OwnsDrawerSessionPopup(popup)) RetireDrawerSessionPopup();
        if (args.PropertyName is null or nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)
            or nameof(MainWindowViewModel.ActiveTerminal) or nameof(MainWindowViewModel.SecondaryTerminal)
            or nameof(MainWindowViewModel.IsTerminalOpen) or nameof(MainWindowViewModel.IsRightPanelOpen)
            or nameof(MainWindowViewModel.IsInspectorTerminal) or nameof(MainWindowViewModel.IsOverlayOpen)
            or nameof(MainWindowViewModel.IsSettingsOpen) or nameof(MainWindowViewModel.IsModelPickerOpen)
            or nameof(MainWindowViewModel.IsComposerMenuOpen) or nameof(MainWindowViewModel.HasProviderQuestion)
            or nameof(MainWindowViewModel.HasPendingPreviewAction) or nameof(MainWindowViewModel.IsViewingNativeAgent)
            or nameof(MainWindowViewModel.IsSearchingThreads) or nameof(MainWindowViewModel.IsThreadFindOpen)
            or nameof(MainWindowViewModel.IsEditingQueuedPrompt) or nameof(MainWindowViewModel.IsBrowsingComposerHistory)
            or nameof(MainWindowViewModel.CurrentProjectActions) or nameof(MainWindowViewModel.ComposerDraftVisit))
            RefreshTerminalSessionMenu();
    }

    private void DrawerMenuTabsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        RetireDrawerSessionPopup();
        RefreshTerminalSessionMenu();
    }

    private bool OwnsDrawerMenuSurface(MainWindow owner, MainWindowViewModel workspace) =>
        !FillAvailableSpace && this.IsAttachedToVisualTree() && ReferenceEquals(DataContext, workspace) &&
        ReferenceEquals(owner.DataContext, workspace) && ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
        ReferenceEquals(owner.FindControl<TerminalDrawer>("Terminal"), this);

    private void RefreshTerminalSessionMenu()
    {
        if (TerminalSessionMenuButton is null) return;
        var visible = _drawerMenuWorkspace is { } workspace && TopLevel.GetTopLevel(this) is MainWindow owner &&
            OwnsDrawerMenuSurface(owner, workspace) && workspace.CaptureOwnedDrawerSessionMenu() is not null;
        TerminalSessionMenuButton.IsVisible = TerminalSessionMenuDivider.IsVisible = visible;
        if (!visible) RetireDrawerSessionPopup();
    }

    private bool OwnsDrawerSessionPopup(DrawerSessionPopup popup) =>
        ReferenceEquals(_drawerSessionPopup, popup) && popup.Flyout.IsOpen && OwnsDrawerMenuSurface(popup.Owner, popup.Workspace) &&
        popup.Owner.IsActive && popup.Owner.IsVisible && popup.Owner.WindowState != WindowState.Minimized && IsEffectivelyVisible &&
        TerminalSessionMenuButton.IsEffectivelyEnabled && TerminalSessionMenuButton.IsEffectivelyVisible &&
        popup.Workspace.OwnsDrawerSessionMenu(popup.Offer);

    private void TerminalSessionMenuOpened(object? sender, EventArgs args)
    {
        if (sender is not Flyout { Content: ScrollViewer { Content: StackPanel list } } flyout) return;
        if (_drawerMenuWorkspace is not { } workspace || TopLevel.GetTopLevel(this) is not MainWindow owner ||
            !OwnsDrawerMenuSurface(owner, workspace) || !owner.IsActive || !owner.IsVisible ||
            owner.WindowState == WindowState.Minimized || !IsEffectivelyVisible || !TerminalSessionMenuButton.IsEffectivelyVisible ||
            !TerminalSessionMenuButton.IsEffectivelyEnabled || workspace.CaptureOwnedDrawerSessionMenu() is not { } offer)
        {
            flyout.Hide();
            return;
        }

        RetireDrawerSessionPopup();
        var popup = new DrawerSessionPopup(flyout, list, owner, workspace, offer);
        _drawerSessionPopup = popup;
        owner.Deactivated += DrawerMenuOwnerChanged;
        owner.DataContextChanged += DrawerMenuOwnerChanged;
        owner.PropertyChanged += DrawerMenuOwnerVisibilityChanged;
        offer.Project.PropertyChanged += DrawerMenuProjectChanged;
        workspace.Settings.PropertyChanged += DrawerMenuProjectChanged;
        foreach (var tab in offer.Sessions)
        {
            var selected = ReferenceEquals(tab, offer.Active);
            var item = Add("TerminalSessionMenuSession", selected ? "✓ " + tab.Title : tab.Title, tab,
                () => workspace.SelectOwnedDrawerSession(offer, tab));
            AutomationProperties.SetName(item, tab.Title);
            if (selected) AutomationProperties.SetHelpText(item, UiText.T("当前终端"));
        }
        Add("TerminalSessionMenuNew", UiText.T("新终端"), null, () => workspace.AddOwnedDrawerSession(offer));
        list.Children.Add(new Separator { Margin = new Thickness(2, 4) });
        if (offer.Scripts.Length == 0)
            Add("TerminalSessionMenuNoScripts", UiText.T("暂无项目脚本"), null, null);
        else
            foreach (var script in offer.Scripts)
                Add("TerminalSessionMenuScript", script.Name, script, () => workspace.RunOwnedDrawerSessionScript(offer, script));

        Button Add(string name, string label, object? tag, Action? action)
        {
            var item = new Button { Name = name, Content = label, Tag = tag,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                IsEnabled = action is not null, Classes = { "ghost", "row" } };
            if (action is not null)
                item.Click += (_, _) =>
                {
                    if (!OwnsDrawerSessionPopup(popup))
                    {
                        if (ReferenceEquals(_drawerSessionPopup, popup)) RetireDrawerSessionPopup();
                        return;
                    }
                    RetireDrawerSessionPopup(); // consume before reentrant focus or command events
                    if (!OwnsDrawerMenuSurface(owner, workspace) || !owner.IsActive || !owner.IsVisible ||
                        owner.WindowState == WindowState.Minimized || !IsEffectivelyVisible ||
                        !TerminalSessionMenuButton.IsEffectivelyVisible || !TerminalSessionMenuButton.IsEffectivelyEnabled ||
                        !workspace.OwnsDrawerSessionMenu(offer)) return;
                    action();
                };
            list.Children.Add(item);
            return item;
        }
    }

    private void DrawerMenuOwnerChanged(object? sender, EventArgs args) => RetireDrawerSessionPopup();

    private void DrawerMenuOwnerVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == IsVisibleProperty || args.Property == Window.WindowStateProperty)
            if (_drawerSessionPopup is { } popup && !OwnsDrawerSessionPopup(popup)) RetireDrawerSessionPopup();
    }

    private void DrawerMenuProjectChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_drawerSessionPopup is { } popup && !OwnsDrawerSessionPopup(popup)) RetireDrawerSessionPopup();
    }

    private void TerminalSessionMenuClosed(object? sender, EventArgs args)
    {
        if (_drawerSessionPopup is { } popup && ReferenceEquals(popup.Flyout, sender))
            RetireDrawerSessionPopup(hide: false);
    }

    private void RetireDrawerSessionPopup(bool hide = true)
    {
        if (_drawerSessionPopup is not { } popup) return;
        _drawerSessionPopup = null;
        popup.Owner.Deactivated -= DrawerMenuOwnerChanged;
        popup.Owner.DataContextChanged -= DrawerMenuOwnerChanged;
        popup.Owner.PropertyChanged -= DrawerMenuOwnerVisibilityChanged;
        popup.Offer.Project.PropertyChanged -= DrawerMenuProjectChanged;
        popup.Workspace.Settings.PropertyChanged -= DrawerMenuProjectChanged;
        popup.List.Children.Clear();
        if (hide && popup.Flyout.IsOpen) popup.Flyout.Hide();
    }
}
