using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed class ProjectFaviconPicker : StackPanel
{
    private sealed record ImageFile(string Name, string RelativePath, string FullPath);

    private readonly ProjectOption _project;
    private readonly Action<ProjectIconAppearance> _select;
    private readonly TextBox _query = new()
    {
        Classes = { "compact" }, PlaceholderText = UiText.T("搜索图像文件…")
    };
    private readonly ListBox _list = new() { Height = 250, Padding = default, Background = Brushes.Transparent };
    private readonly TextBlock _status = new()
    {
        Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0),
        Text = UiText.T("正在索引项目文件…"), IsHitTestVisible = false
    };
    private readonly TextBlock _heading;
    private readonly TextBlock _error = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<ImageFile>? _files;
    private bool _indexFailed;

    internal bool IsBusy { get; private set; }

    internal ProjectFaviconPicker(ProjectOption project, bool canBrowse, Func<Task<string?>> browse,
        Action<ProjectIconAppearance> select)
    {
        _project = project;
        _select = select;
        Spacing = 10;
        Margin = new Thickness(18);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, UiText.T("选择项目图标文件"));
        AutomationProperties.SetName(_query, UiText.T("搜索图像文件…"));
        AutomationProperties.SetName(_list, UiText.T("图像文件"));
        _heading = new() { Text = project.Name, Classes = { "muted" }, FontSize = 12, IsVisible = false };
        _list.ItemTemplate = new FuncDataTemplate<ImageFile>((file, _) => file is null ? null : CreateRow(file));
        _list.AddHandler(PointerReleasedEvent, SelectRow, RoutingStrategies.Bubble, handledEventsToo: true);
        _query.TextChanged += (_, _) => FilterFiles();
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        footer.Children.Add(new TextBlock
        {
            Text = UiText.T("↑↓ 导航 · Enter 选择图标 · Esc 关闭"), Classes = { "muted" }, FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (canBrowse)
        {
            var browseButton = new Button { Classes = { "soft" }, Content = UiText.T(OperatingSystem.IsMacOS()
                ? "在访达中打开" : OperatingSystem.IsWindows() ? "在文件资源管理器中打开" : "在文件管理器中打开") };
            browseButton.Click += async (_, _) => await BrowseAsync(browse);
            Grid.SetColumn(browseButton, 1);
            footer.Children.Add(browseButton);
        }
        Children.Add(_query);
        Children.Add(_heading);
        Children.Add(new Grid { Children = { _list, _status } });
        _error[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("WarningBrush");
        Children.Add(_error);
        Children.Add(footer);
    }

    internal async Task OpenAsync()
    {
        _query.Focus();
        try
        {
            IReadOnlyList<string> paths = [];
            if (Path.IsPathFullyQualified(_project.Location) && Directory.Exists(_project.Location))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    paths = await new GitWorkspaceService().ListWorkspaceFilesAsync(_project.Location, timeout.Token);
                }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
                {
                    paths = await Task.Run(() => EnumerateImages(_project.Location));
                }
            }
            _files = await Task.Run(() => paths.Where(ProjectFavicon.IsImagePath)
                .Select(path => (Relative: path, Full: ProjectFavicon.WorkspaceImagePath(_project.Location, path)))
                .Where(path => path.Full is not null && File.Exists(path.Full))
                .Select(path => new ImageFile(Path.GetFileName(path.Relative), path.Relative, path.Full!)).ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _indexFailed = true;
        }
        FilterFiles();
    }

    private static string[] EnumerateImages(string root)
    {
        var ignored = new HashSet<string>([".git", "node_modules", ".venv", "bin", "obj"], StringComparer.OrdinalIgnoreCase);
        var directories = new Queue<string>();
        directories.Enqueue(root);
        var files = new List<string>();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        while (!budget.IsCancellationRequested && directories.TryDequeue(out var directory))
        {
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
            {
                if (budget.IsCancellationRequested) break;
                if (ignored.Contains(entry.Name)) continue;
                if (entry is DirectoryInfo) directories.Enqueue(entry.FullName);
                else if (ProjectFavicon.IsImagePath(entry.Name))
                    files.Add(Path.GetRelativePath(root, entry.FullName).Replace(Path.DirectorySeparatorChar, '/'));
            }
        }
        return files.ToArray();
    }

    private void FilterFiles()
    {
        var query = _query.Text?.Trim().TrimStart('@', '.', '/') ?? "";
        _error.IsVisible = false;
        var search = string.Concat(query.Where(character => !char.IsWhiteSpace(character))).ToLowerInvariant();
        var results = (_files ?? []).Where(file => Matches(file.RelativePath, search))
            .OrderByDescending(file => file.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .ThenBy(file => file.RelativePath.Length).ThenBy(file => file.RelativePath, StringComparer.Ordinal)
            .Take(200).ToArray();
        _list.ItemsSource = results;
        _list.SelectedIndex = results.Length > 0 ? 0 : -1;
        if (results.Length > 0) _list.ScrollIntoView(0);
        _heading.IsVisible = results.Length > 0;
        _status.IsVisible = results.Length == 0;
        _status.Text = UiText.T(_indexFailed ? "无法读取当前项目文件" : _files is null
            ? (search.Length == 0 ? "正在索引项目文件…" : "正在搜索项目文件…")
            : search.Length == 0 ? "未找到图像文件。" : "未找到匹配的图像文件。");
    }

    private static bool Matches(string path, string query)
    {
        var index = 0;
        foreach (var character in path)
        {
            if (index == query.Length) return true;
            if (char.ToLowerInvariant(character) == query[index]) index++;
        }
        return index == query.Length;
    }

    private Control CreateRow(ImageFile file)
    {
        var thumbnail = new ProjectBadge { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        var fallback = new SymbolIcon { IconKey = "FileIcon", Width = 16, Height = 16, StrokeThickness = 1.2 };
        fallback[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension("SecondaryTextBrush");
        var preview = new Grid { Width = 22, Children = { fallback, thumbnail } };
        var label = new StackPanel { Spacing = 2, Children =
        {
            new TextBlock { Text = file.Name, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = file.RelativePath, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "muted" }, FontSize = 11 }
        } };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { preview, label } };
        Grid.SetColumn(label, 1);
        AutomationProperties.SetName(row, file.RelativePath);
        row.PointerEntered += (_, _) => _list.SelectedItem = file;
        thumbnail.AttachedToVisualTree += async (_, _) =>
        {
            if (thumbnail.Appearance is not null) return;
            if (await Task.Run(() => ProjectFavicon.TryLoad(file.FullPath)) is not { } bitmap) return;
            if (!thumbnail.IsAttachedToVisualTree() || thumbnail.Appearance is not null)
            {
                bitmap.Dispose();
                return;
            }
            thumbnail.Appearance = new(ProjectIconKind.File, file.RelativePath) { Image = bitmap };
            fallback.IsVisible = false;
        };
        return row;
    }

    private async void SelectRow(object? sender, PointerReleasedEventArgs args)
    {
        if (args.InitialPressMouseButton != MouseButton.Left || args.Source is not Visual source) return;
        var row = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
        if (row?.DataContext is ImageFile file)
            await ApplyAsync(file.RelativePath);
    }

    private async void HandleKeys(object? sender, KeyEventArgs args)
    {
        if (args.Key is Key.Up or Key.Down && _list.ItemCount > 0)
        {
            args.Handled = true;
            _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + (args.Key == Key.Up ? -1 : 1), 0, _list.ItemCount - 1);
            _list.ScrollIntoView(_list.SelectedIndex);
        }
        else if (args.Key == Key.Enter && _list.SelectedItem is ImageFile file &&
                 (args.Source is TextBox or ListBoxItem or ListBox))
        {
            args.Handled = true;
            await ApplyAsync(file.RelativePath);
        }
    }

    private async Task BrowseAsync(Func<Task<string?>> browse)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (await browse() is { } path)
                await ReadAndSelectAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            ShowError("无法打开图像选择器。");
        }
        finally
        {
            IsBusy = false;
            if (this.IsAttachedToVisualTree()) _query.Focus();
        }
    }

    private async Task ApplyAsync(string path)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await ReadAndSelectAsync(path); }
        finally { IsBusy = false; }
    }

    private async Task ReadAndSelectAsync(string path)
    {
        var icon = ProjectFavicon.IsImagePath(path)
            ? await Task.Run(() => ProjectFavicon.ReadFile(_project.Location, path)) : null;
        if (icon is not null) _select(icon);
        else ShowError("无法读取图像。");
    }

    private void ShowError(string text)
    {
        _error.Text = UiText.T(text);
        _error.IsVisible = true;
    }
}
