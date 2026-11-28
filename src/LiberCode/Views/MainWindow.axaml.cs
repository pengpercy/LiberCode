using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow : Window
{
    private SettingsWindow? _settingsWindow;
    private MainWindowViewModel? _workspace;
    private double _sidebarWidth = 244;
    private double _inspectorWidth = 450;

    public MainWindow()
    {
        InitializeComponent();
        ApplyDesktopChrome(this);
        AddHandler(KeyDownEvent, HandleWorkspaceKeys, RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) => AttachWorkspace(DataContext as MainWindowViewModel);
        SizeChanged += (_, _) =>
        {
            if (_workspace is not null)
                ArrangeInspector(_workspace);
        };
    }

    internal static void ApplyDesktopChrome(Window window)
    {
        if (OperatingSystem.IsMacOS())
        {
            window.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None];
            MacTitleBarInsets.AttachTrafficLightsCentering(window, titleBarHeight: 40);
        }

        if (DesktopWindowChrome.LinuxButtonSide is { } side)
        {
            var key = side == CaptionButtonSide.Left ? "LinuxCaptionOnLeft" : "LinuxCaptionOnRight";
            if (Application.Current?.TryFindResource(key, out var resource) == true && resource is ControlTheme theme)
                window.WindowDecorationsTheme = theme;
        }
    }

    private void AttachWorkspace(MainWindowViewModel? workspace)
    {
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= WorkspaceChanged;
            _workspace.Settings.PropertyChanged -= SettingsChanged;
        }
        _workspace = workspace;
        if (workspace is null)
            return;

        workspace.PropertyChanged += WorkspaceChanged;
        workspace.Settings.PropertyChanged += SettingsChanged;
        ArrangeInspector(workspace);
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not MainWindowViewModel workspace)
            return;

        switch (args.PropertyName)
        {
            case nameof(MainWindowViewModel.IsSettingsOpen):
                ShowSettings(workspace);
                break;
            case nameof(MainWindowViewModel.IsRightPanelOpen):
                MoveDetailsButton(workspace.IsRightPanelOpen);
                ArrangeInspector(workspace);
                break;
            case nameof(MainWindowViewModel.IsRightPanelMaximized):
            case nameof(MainWindowViewModel.IsSidebarOpen):
            case nameof(MainWindowViewModel.IsThreadDetailsOpen):
                ArrangeInspector(workspace);
                break;
        }
    }

    private void MoveDetailsButton(bool split)
    {
        var source = split ? ClosedPanelDetailsButton : SplitPanelDetailsButton;
        var destination = split ? SplitPanelDetailsButton : ClosedPanelDetailsButton;
        if (source.TranslatePoint(default, this) is not { } from)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!destination.IsVisible || destination.TranslatePoint(default, this) is not { } to)
                return;
            var distance = from.X - to.X;
            if (Math.Abs(distance) < 1)
                return;

            var offset = new TranslateTransform(distance, 0);
            destination.RenderTransform = offset;
            offset.Transitions =
            [
                new DoubleTransition
                {
                    Property = TranslateTransform.XProperty,
                    Duration = TimeSpan.FromMilliseconds(160),
                    Easing = new CubicEaseOut()
                }
            ];
            offset.X = 0;
        }, DispatcherPriority.Loaded);
    }

    private void SettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is SettingsViewModel settings && args.PropertyName == nameof(SettingsViewModel.DeviceTheme) &&
            Application.Current is { } app)
            app.RequestedThemeVariant = settings.DeviceTheme switch
            {
                "浅色" => ThemeVariant.Light,
                "深色" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
    }

    private void ShowSettings(MainWindowViewModel workspace)
    {
        if (!workspace.IsSettingsOpen)
        {
            _settingsWindow?.Close();
            return;
        }
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow { DataContext = workspace.Settings };
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            workspace.IsSettingsOpen = false;
        };
        _settingsWindow.Show(this);
    }

    private void ArrangeInspector(MainWindowViewModel workspace)
    {
        var maximized = workspace.IsRightPanelMaximized;
        var leading = workspace.IsSidebarOpen ? 1 : 0;
        var conversationSpan = (workspace.IsRightPanelOpen ? 2 : 3) - leading;
        Grid.SetColumn(ConversationPane, leading);
        Grid.SetColumnSpan(ConversationPane, conversationSpan);
        Grid.SetColumn(Inspector, maximized ? leading : 2);
        Grid.SetColumnSpan(Inspector, maximized ? 3 - leading : 1);
        Sidebar.Width = ClampSidebarWidth(workspace, _sidebarWidth);
        Inspector.Width = maximized ? double.NaN : ClampInspectorWidth(workspace, _inspectorWidth);
        Grid.SetRowSpan(Inspector, maximized ? 1 : 2);
        Grid.SetColumn(Terminal, leading);
        Grid.SetColumnSpan(Terminal, maximized ? 3 - leading : conversationSpan);
        var conversationWidth = Bounds.Width - (workspace.IsSidebarOpen ? Sidebar.Width : 0)
            - (workspace.IsRightPanelOpen ? Inspector.Width : 0);
        var reserveDetailsSpace = conversationWidth >= 1010;
        Grid.SetColumn(DetailsPane, reserveDetailsSpace ? 1 : 0);
        Terminal.Margin = new Thickness(0, 0, reserveDetailsSpace && workspace.IsThreadDetailsOpen ? 298 : 0, 0);
    }

    private double ClampSidebarWidth(MainWindowViewModel workspace, double width)
    {
        if (Bounds.Width <= 0)
            return Math.Clamp(width, 200, 420);
        var rightUsed = workspace.IsRightPanelOpen && !workspace.IsRightPanelMaximized ? _inspectorWidth : 0;
        var max = Math.Max(200, Math.Min(420, Bounds.Width - rightUsed - 390));
        return Math.Clamp(width, 200, max);
    }

    private double ClampInspectorWidth(MainWindowViewModel workspace, double width) =>
        Bounds.Width <= 0
            ? Math.Max(292, width)
            : Math.Clamp(width, 292, Math.Max(292, Bounds.Width - (workspace.IsSidebarOpen ? Sidebar.Width : 0) - 390));

    private void ResizeSidebar(object? sender, VectorEventArgs args)
    {
        if (_workspace is { IsSidebarOpen: true } workspace)
        {
            _sidebarWidth = ClampSidebarWidth(workspace, Sidebar.Width + args.Vector.X);
            ArrangeInspector(workspace);
        }
    }

    private void ResizeInspector(object? sender, VectorEventArgs args)
    {
        if (_workspace is { ShowThreadHeaderDetails: true } workspace)
        {
            _inspectorWidth = ClampInspectorWidth(workspace, Inspector.Width - args.Vector.X);
            ArrangeInspector(workspace);
        }
    }

    internal static void MoveTitleBar(Window window, PointerPressedEventArgs args)
    {
        if (!args.GetCurrentPoint(window).Properties.IsLeftButtonPressed)
            return;
        // ElementRole="TitleBar" 已处理原生双击缩放/最大化，仅在单击时启动拖拽以避免竞态还原
        if (args.ClickCount == 1)
        {
            window.BeginMoveDrag(args);
            args.Handled = true;
        }
    }

    private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs args) => MoveTitleBar(this, args);
    private void PreviousThread(object? sender, RoutedEventArgs args) => StepThread(-1);
    private void NextThread(object? sender, RoutedEventArgs args) => StepThread(1);

    private void StepThread(int direction)
    {
        if (_workspace?.ActiveThread is not { } active)
            return;

        var index = _workspace.Threads.IndexOf(active) + direction;
        if (index >= 0 && index < _workspace.Threads.Count)
            _workspace.SelectThreadCommand.Execute(_workspace.Threads[index]);
    }

    private void HandleWorkspaceKeys(object? sender, KeyEventArgs args)
    {
        if (args.Handled || _workspace is not { } workspace)
            return;

        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == modifier)
        {
            switch (args.Key)
            {
                case Key.K: workspace.OpenSearchCommand.Execute(null); break;
                case Key.N: workspace.OpenNewThreadCommand.Execute(null); break;
                case Key.OemComma: workspace.IsSettingsOpen = true; break;
                case Key.Enter when !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen: workspace.SendPromptCommand.Execute(null); break;
                default: return;
            }
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && workspace.IsOverlayOpen)
        {
            workspace.CloseOverlayCommand.Execute(null);
            args.Handled = true;
        }
    }
}
