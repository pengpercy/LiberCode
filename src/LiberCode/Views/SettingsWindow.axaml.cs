using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using LiberCode.Helpers;
using LiberCode.Controls;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.Views;

public partial class SettingsWindow : Window
{
    private SettingsViewModel? _settings;
    private SettingsPage? _pendingAnchor;
    private Flyout? _restoreMenu;
    private Flyout? _scopeMenu;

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

    private async void ChooseProjectIcon(object? sender, RoutedEventArgs args)
    {
        if (_settings is not { SelectedProject: { } project } settings)
            return;
        if (await new ProjectIconPicker(project).ShowDialog<ProjectIconAppearance?>(this) is { } icon)
            settings.ApplyProjectIcon(project, icon);
    }

    private async void ChooseProjectIconFile(object? sender, RoutedEventArgs args)
    {
        if (_settings is not { SelectedProject: { } project } settings || !StorageProvider.CanOpen)
            return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.T("选择项目图标文件"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.T("图像文件")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp", "*.ico"] }]
            });
            if (files.FirstOrDefault() is not { } file)
                return;

            using (file)
            await using (var stream = await file.OpenReadAsync())
            {
                var png = await Task.Run(() => ReadProjectIconImage(stream));
                using var thumbnail = new MemoryStream(png);
                var icon = new ProjectIconAppearance(ProjectIconKind.Image, Convert.ToBase64String(png)) { Image = new Bitmap(thumbnail) };
                settings.ApplyProjectIcon(project, icon);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            settings.ProjectIconFeedback = UiText.T("无法读取图像。请选择最大 8 MB、边长不超过 4096 像素的图像。");
        }
    }

    private static byte[] ReadProjectIconImage(Stream stream)
    {
        if (!stream.CanSeek || stream.Length > 8 * 1024 * 1024)
            throw new InvalidDataException();
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width is <= 0 or > 4096 || codec.Info.Height is <= 0 or > 4096)
            throw new InvalidDataException();

        // Persist a small PNG so the icon survives a move or deletion of its source file.
        using var original = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
        var scale = Math.Min(1, 128.0 / Math.Max(original.Width, original.Height));
        var size = new SKSizeI(Math.Max(1, (int)Math.Round(original.Width * scale)), Math.Max(1, (int)Math.Round(original.Height * scale)));
        using var resized = scale < 1 ? original.Resize(size, new SKSamplingOptions(SKFilterMode.Linear)) : null;
        using var png = (resized ?? original).Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException();
        return png.ToArray();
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
