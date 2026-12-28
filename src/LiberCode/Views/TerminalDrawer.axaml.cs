using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class TerminalDrawer : UserControl
{
    public static readonly StyledProperty<double> DrawerHeightProperty =
        AvaloniaProperty.Register<TerminalDrawer, double>(nameof(DrawerHeight), 220);

    public double DrawerHeight
    {
        get => GetValue(DrawerHeightProperty);
        set => SetValue(DrawerHeightProperty, value);
    }

    private bool _fillAvailableSpace;
    public bool FillAvailableSpace
    {
        get => _fillAvailableSpace;
        set
        {
            _fillAvailableSpace = value;
            SetAndRaise(ContentHeightProperty, ref _contentHeight, value ? double.NaN : DrawerHeight);
            SetAndRaise(TopBorderThicknessProperty, ref _topBorderThickness, value ? new Thickness(0) : new Thickness(0, 1, 0, 0));
            RefreshTerminalSessionMenu();
        }
    }

    public static readonly DirectProperty<TerminalDrawer, double> ContentHeightProperty =
        AvaloniaProperty.RegisterDirect<TerminalDrawer, double>(nameof(ContentHeight), drawer => drawer.ContentHeight);
    private double _contentHeight = 220;
    public double ContentHeight => _contentHeight;

    public static readonly DirectProperty<TerminalDrawer, Thickness> TopBorderThicknessProperty =
        AvaloniaProperty.RegisterDirect<TerminalDrawer, Thickness>(nameof(TopBorderThickness), drawer => drawer.TopBorderThickness);
    private Thickness _topBorderThickness = new(0, 1, 0, 0);
    public Thickness TopBorderThickness => _topBorderThickness;

    public void FocusTerminal() => FocusTerminalPane(0);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DrawerHeightProperty && !FillAvailableSpace)
            SetAndRaise(ContentHeightProperty, ref _contentHeight, DrawerHeight);
    }

    public TerminalDrawer()
    {
        InitializeComponent();
        BindTerminalSessionMenu();
        if (!OperatingSystem.IsLinux()) return;
        BindForegroundHint();
        var item = new MenuItem { Name = "OpenLocalLinuxPtyTerminal" };
        var menu = new ContextMenu { Items = { item } };
        menu.Opened += (_, _) => item.Header = UiText.T("新建 Linux PTY 终端…");
        item.Click += (_, _) => OpenLocalLinuxPtyTerminal();
        TerminalAddButton.ContextMenu = menu;
    }

    private bool _terminalClosePending;

    private async void CloseTerminalFromToolbar(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (_terminalClosePending || !ReferenceEquals(sender, TerminalCloseButton) || !TerminalCloseButton.IsEffectivelyVisible ||
            DataContext is not MainWindowViewModel workspace)
            return;

        // Only this bottom-drawer button and its ordinary single local pane
        // opt into the preference. Keyboard, inspector and split stay as before.
        if (workspace.IsStaticPreview || !workspace.Settings.ConfirmTerminalDrawerClose || FillAvailableSpace ||
            !workspace.IsTerminalOpen || workspace.IsRightPanelOpen && workspace.IsInspectorTerminal ||
            workspace.SecondaryTerminal is not null ||
            workspace.ActiveTerminal is not { RemoteHost: null, LifecycleRoute: null,
                InteractiveRoute: { Host: null, ThreadId.Length: > 0 } route } terminal)
        {
            workspace.CloseTerminalCommand.Execute(null);
            return;
        }

        if (TopLevel.GetTopLevel(this) is not MainWindow owner ||
            !ReferenceEquals(owner.FindControl<TerminalDrawer>("Terminal"), this))
            return;

        var scope = workspace.CaptureInspectorTerminalFocusOwner();
        bool CurrentOwner()
        {
            var current = workspace.CaptureInspectorTerminalFocusOwner();
            return !FillAvailableSpace && owner.IsVisible && IsEffectivelyVisible && TerminalCloseButton.IsEffectivelyVisible &&
                ReferenceEquals(TopLevel.GetTopLevel(this), owner) && ReferenceEquals(owner.DataContext, workspace) &&
                ReferenceEquals(DataContext, workspace) && ReferenceEquals(PrimaryTerminalCanvas.Session, terminal) &&
                workspace.Settings.ConfirmTerminalDrawerClose && workspace.IsTerminalOpen &&
                !(workspace.IsRightPanelOpen && workspace.IsInspectorTerminal) &&
                workspace.SecondaryTerminal is null && ReferenceEquals(workspace.ActiveTerminal, terminal) &&
                workspace.Terminals.Any(tab => ReferenceEquals(tab, terminal)) &&
                ReferenceEquals(terminal.InteractiveRoute, route) &&
                scope.Visit == current.Visit && route.Matches(current.Route);
        }

        if (!CurrentOwner()) return;
        _terminalClosePending = true;
        var invalidated = false;
        void CheckWorkspace(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(MainWindowViewModel.ActiveTerminal) or nameof(MainWindowViewModel.SecondaryTerminal)
                or nameof(MainWindowViewModel.IsTerminalOpen) or nameof(MainWindowViewModel.ComposerDraftVisit)
                or nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.IsInspectorTerminal))
                invalidated = true;
        }
        void CheckSetting(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsViewModel.ConfirmTerminalDrawerClose)) invalidated = true;
        }
        void Detach(object? _, VisualTreeAttachmentEventArgs e) => invalidated = true;
        void ContextChange(object? _, EventArgs e) => invalidated = true;
        void VisibilityChange(object? _, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty && e.Sender is Visual { IsVisible: false })
                invalidated = true;
        }
        void ChangeTabs(object? _, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (!workspace.Terminals.Any(tab => ReferenceEquals(tab, terminal))) invalidated = true;
        }

        workspace.PropertyChanged += CheckWorkspace;
        workspace.Settings.PropertyChanged += CheckSetting;
        workspace.Terminals.CollectionChanged += ChangeTabs;
        DataContextChanged += ContextChange;
        owner.DataContextChanged += ContextChange;
        PropertyChanged += VisibilityChange;
        owner.PropertyChanged += VisibilityChange;
        DetachedFromVisualTree += Detach;
        try
        {
            if (await LiberCode.Controls.PreviewDialog.ConfirmAsync(owner, "关闭终端？", "关闭终端",
                    UiText.T("关闭会停止终端进程并清除其历史记录。"), defaultAccept: false) &&
                !invalidated && CurrentOwner())
                workspace.CloseTerminalCommand.Execute(null);
        }
        finally
        {
            workspace.PropertyChanged -= CheckWorkspace;
            workspace.Settings.PropertyChanged -= CheckSetting;
            workspace.Terminals.CollectionChanged -= ChangeTabs;
            DataContextChanged -= ContextChange;
            owner.DataContextChanged -= ContextChange;
            PropertyChanged -= VisibilityChange;
            owner.PropertyChanged -= VisibilityChange;
            DetachedFromVisualTree -= Detach;
            _terminalClosePending = false;
        }
    }

    private async void OpenLocalLinuxPtyTerminal()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || DataContext is not MainWindowViewModel workspace) return;
        bool CurrentView() => IsEffectivelyVisible && owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            ReferenceEquals(DataContext, workspace);
        var status = await workspace.OpenLocalLinuxPtyTerminalAsync(CurrentView);
        if (status is null || !CurrentView()) return;

        var acknowledge = new Button
        {
            Content = UiText.T("确认"), IsDefault = true, IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Title = UiText.T("Linux PTY 终端"), Width = 360, CanResize = false,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 12,
                Children = { new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap }, acknowledge }
            }
        };
        acknowledge.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }
}
