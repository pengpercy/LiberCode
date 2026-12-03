using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Helpers;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class SettingsWindow : Window
{
    private SettingsViewModel? _settings;
    private SettingsPage? _pendingAnchor;
    private Flyout? _restoreMenu;
    private Flyout? _scopeMenu;
    private Control? _projectIconReturnFocus;

    public SettingsWindow()
    {
        InitializeComponent();
        MainWindow.ApplyDesktopChrome(this, titleBarHeight: 34);
        LeftCaptionSpace.Width = DesktopWindowChrome.LeftCaptionInset;
        LeftCaptionSpace.IsVisible = DesktopWindowChrome.ButtonsOnLeft;
        SmallAppIcon.IsVisible = !DesktopWindowChrome.ButtonsOnLeft;
        DesktopWindowChrome.AttachRightCaptionSpace(this, RightCaptionSpace);
        DataContextChanged += (_, _) =>
        {
            CloseProjectIconOverlay();
            if (_settings is not null)
                _settings.NavigateRequested -= JumpToAnchor;
            _settings = DataContext as SettingsViewModel;
            if (_settings is not null)
                _settings.NavigateRequested += JumpToAnchor;
        };
        Opened += (_, _) =>
        {
            if (_settings?.SelectedPage is { } page)
                JumpToAnchor(page);
        };
        Closed += (_, _) =>
        {
            CloseProjectIconOverlay();
            if (_settings is not null)
            {
                _settings.NavigateRequested -= JumpToAnchor;
                _settings.CloseOverlaysCommand.Execute(null);
            }
        };
        SettingsScroll.LayoutUpdated += (_, _) => AlignLastSection();
    }

    private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs args) => MainWindow.MoveTitleBar(this, args);

    private async void BrowseProviderExecutable(object? sender, RoutedEventArgs args)
    {
        var settings = _settings;
        if (settings is null || !StorageProvider.CanOpen) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.T("选择可执行文件"), AllowMultiple = false
        });
        if (settings.IsProviderInstanceOpen && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            settings.ProviderPath = path;
    }

    private void SelectAnchor(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SettingsPage page })
            _settings?.SelectPage(page);
    }

    private void ChooseProjectIcon(object? sender, RoutedEventArgs args)
    {
        if (ProjectIconOverlay.IsVisible || _settings is not { SelectedProject: { } project } settings)
            return;
        var picker = new ProjectIconPicker(project, icon =>
        {
            CloseProjectIconOverlay();
            if (icon is not null && ReferenceEquals(_settings, settings))
                settings.ApplyProjectIcon(project, icon);
        });
        picker.Loaded += (_, _) => picker.FocusInitialControl();
        ShowProjectIconOverlay(picker, sender as Control);
    }

    private void ChooseProjectIconFile(object? sender, RoutedEventArgs args)
    {
        if (ProjectIconOverlay.IsVisible || _settings is not { SelectedProject: { IsRemote: false } project } settings)
            return;
        ProjectFaviconPicker? picker = null;
        picker = new ProjectFaviconPicker(project, StorageProvider.CanOpen &&
            (!OperatingSystem.IsWindows() || Path.IsPathFullyQualified(project.Location)), () => BrowseProjectIconAsync(project), icon =>
        {
            if (ReferenceEquals(ProjectIconDialog.Content, picker) && ReferenceEquals(_settings, settings))
            {
                CloseProjectIconOverlay();
                if (!settings.ApplyProjectIcon(project, icon))
                    icon.Image?.Dispose();
            }
            else
                icon.Image?.Dispose();
        });
        picker.Loaded += async (_, _) => await picker.OpenAsync();
        ShowProjectIconOverlay(picker, sender as Control);
    }

    private async Task<string?> BrowseProjectIconAsync(ProjectOption project)
    {
        using var start = Path.IsPathFullyQualified(project.Location) && Directory.Exists(project.Location)
            ? await StorageProvider.TryGetFolderFromPathAsync(project.Location) : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.T("选择项目图标文件"), AllowMultiple = false, SuggestedStartLocation = start,
            FileTypeFilter = [new FilePickerFileType(UiText.T("图像文件"))
            {
                Patterns = ProjectFavicon.Extensions.Select(extension => "*" + extension).ToArray()
            }]
        });
        using var file = files.FirstOrDefault();
        if (file is null) return null;
        return file.TryGetLocalPath() ?? throw new IOException();
    }

    private void ShowProjectIconOverlay(Control picker, Control? trigger)
    {
        _projectIconReturnFocus = trigger;
        ProjectIconDialog.Content = picker;
        ProjectIconOverlay.IsVisible = true;
    }

    private void CloseProjectIconOverlay()
    {
        ProjectIconOverlay.IsVisible = false;
        ProjectIconDialog.Content = null;
        var trigger = _projectIconReturnFocus;
        _projectIconReturnFocus = null;
        if (IsVisible) trigger?.Focus();
    }

    private void DismissProjectIconOverlay(object? sender, PointerPressedEventArgs args)
    {
        if (!ReferenceEquals(args.Source, sender)) return;
        CloseProjectIconOverlay();
        args.Handled = true;
    }

    private void ResetProjectIcon(object? sender, RoutedEventArgs args)
    {
        if (_settings is { SelectedProject: { } project } settings)
            settings.ApplyProjectIcon(project, null);
    }

    private IEnumerable<ContentPresenter> Anchors() => SettingsSections.GetRealizedContainers()
        .OfType<ContentPresenter>();

    private Control Viewport => SettingsScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault()
        ?? (Control)SettingsScroll;

    private void AlignLastSection()
    {
        // Leave enough trailing space to align even the last section with the top of the viewport.
        if (Anchors().LastOrDefault() is { } last)
        {
            var height = Math.Max(0, SettingsScroll.Viewport.Height - last.Bounds.Height - 16);
            if (Math.Abs(height - SettingsEndSpace.Height) > 1 || double.IsNaN(SettingsEndSpace.Height))
                SettingsEndSpace.Height = height;
        }
    }

    private void JumpToAnchor(SettingsPage page)
    {
        _pendingAnchor = page;
        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingAnchor != page)
                return;

            var anchor = Anchors().FirstOrDefault(container => ReferenceEquals(container.Content, page));
            if (anchor?.TranslatePoint(default, Viewport) is { } point)
            {
                var offset = Math.Max(0, SettingsScroll.Offset.Y + point.Y - 12);
                SettingsScroll.Offset = new Vector(0, offset);
            }
            _pendingAnchor = null;
        }, DispatcherPriority.Loaded);
    }

    private void TrackAnchor(object? sender, ScrollChangedEventArgs args)
    {
        if (_pendingAnchor is not null || args.OffsetDelta.Y == 0)
            return;

        var visible = Anchors().TakeWhile(anchor => anchor.TranslatePoint(default, Viewport) is { Y: <= 14 })
            .LastOrDefault() ?? Anchors().FirstOrDefault();
        if (visible?.Content is SettingsPage page)
            _settings?.TrackPage(page);
    }

    private void ConfirmRestore(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SettingsPage page })
        {
            _restoreMenu?.Hide();
            _settings?.RestoreDefaults(page);
        }
    }

    private void CancelRestore(object? sender, RoutedEventArgs args) => _restoreMenu?.Hide();

    private void OpenRestoreMenu(object? sender, EventArgs args) => _restoreMenu = sender as Flyout;
    private void OpenScopeMenu(object? sender, EventArgs args) => _scopeMenu = sender as Flyout;

    private void PrepareDropdownFlyout(object? sender, EventArgs args)
    {
        if (sender is not PopupFlyoutBase flyout) return;
        // Keep the menu in the settings window alongside its anchor.
        flyout.Popup.ShouldUseOverlayLayer = true;
        DropdownMotion.SetAnimateOpen(flyout.Popup, true);
    }

    private void ChooseScope(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string scope })
        {
            _scopeMenu?.Hide();
            if (_settings is not null)
                _settings.Scope = scope;
        }
    }

    private void ChooseScopeOption(object? sender, RoutedEventArgs args) => ChooseScope(sender, args);

    private void DismissOverlay(object? sender, PointerPressedEventArgs args)
    {
        if (ReferenceEquals(args.Source, sender))
        {
            _settings?.CloseOverlaysCommand.Execute(null);
            args.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (ProjectIconOverlay.IsVisible)
        {
            if (args.Key == Key.Escape && !args.Handled)
            {
                CloseProjectIconOverlay();
                args.Handled = true;
            }
            return;
        }
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == modifier && args.Key == Key.F)
        {
            SettingsSearch.Focus();
            args.Handled = true;
        }
        else if (args.Key == Key.Escape && !args.Handled)
        {
            if (_settings is { IsAddProviderOpen: true } or { IsProviderInstanceOpen: true }
                or { IsAddEnvironmentOpen: true } or { IsResetConfirmOpen: true })
            {
                _settings.CloseOverlaysCommand.Execute(null);
                args.Handled = true;
                return;
            }

            Close();
            args.Handled = true;
        }
    }
}
