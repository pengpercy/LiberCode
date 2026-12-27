using Avalonia;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Projects;
using LiberCode.Core.Composer;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public sealed record ProjectFolderChoice(string Path, string Name, string Icon)
{
    internal bool IsLiteralPrefix { get; init; } = true;
}

public partial class WorkspaceFlyout : UserControl
{
    private IInputElement? _projectReturnFocus;
    private int _projectSession;
    private int _folderQuery;
    private sealed record FolderPrefixSnapshot(MainWindowViewModel Owner, int Session, int Query,
        string Text, string Directory, string Prefix, ProjectFolderChoice[] Rows);
    private FolderPrefixSnapshot? _folderPrefixSnapshot;
    private bool _pickingFolder;
    private bool _pickingCloneDestination;
    private long _cloneForm;
    private long _cloneEdit;
    private CancellationTokenSource? _projectClone;

    internal Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>? CloneDestinationChooser { get; set; }

    public WorkspaceFlyout()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) =>
        {
            ++_cloneForm;
            _projectClone?.Cancel();
            _managedFolderCreation?.Cancel();
        };
        ProjectPalette.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty)
                UpdateProjectPalette();
        };
        CloneRepositoryInput.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            ++_cloneEdit;
            if (_projectClone is null && (CloneRepositoryProgress.Text == UiText.T(CloneReviewHint) ||
                CloneRepositoryProgress.Text == UiText.T(CloneBrowserReviewHint)))
                CloneRepositoryProgress.Text = "";
        };
        CloneDestinationInput.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) ++_cloneEdit;
        };
        ProjectClone.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty) ++_cloneForm;
        };
        PropertyChanged += (_, change) =>
        {
            if (change.Property == DataContextProperty) ++_cloneForm;
        };
        ProjectPathField.PastingFromClipboard += PasteProjectPath;
        ProjectPalette.AddHandler(KeyDownEvent, HandleProjectKeys, RoutingStrategies.Tunnel);
        ProjectFolderList.AddHandler(PointerReleasedEvent, OpenFolderRow, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private MainWindowViewModel? Workspace => DataContext as MainWindowViewModel;

    private async void ReviewNewThreadPromptShareLink(object? sender, RoutedEventArgs args)
    {
        if (Workspace is not { } workspace || TopLevel.GetTopLevel(this) is not Window owner ||
            workspace.CaptureNewThreadPromptShareTarget() is not { } target)
            return;

        await Composer.ShowPromptShareReviewAsync<PromptSharePreview>(owner, static pasted =>
        {
            var result = PromptSharePreviewParser.ParseForNewThreadDraft(pasted);
            return (result.Preview, result.Error);
        }, static preview => preview,
            preview => ReferenceEquals(Workspace, workspace) ? workspace.ApplyNewThreadPromptShare(target, preview)
                : PromptShareDraftStatus.DestinationChanged);
    }

    private void UpdateProjectPalette()
    {
        var session = ++_projectSession;
        if (ProjectPalette.IsVisible)
        {
            _projectReturnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            ProjectSourceField.Text = "";
            ShowProjectSources();
            return;
        }

        _projectClone?.Cancel();
        CloseManagedFolderForm();
        ClearProjectFolders();
        var previousFocus = _projectReturnFocus;
        _projectReturnFocus = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (session == _projectSession && Workspace is { IsOverlayOpen: false })
                previousFocus?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void DismissOverlay(object? sender, PointerPressedEventArgs args)
    {
        if (Workspace is not { } workspace || workspace.IsAddProjectOpen && _pickingFolder)
            return;

        if (workspace.IsAddProjectOpen)
            args.Handled = true;
        workspace.CloseOverlayCommand.Execute(null);
    }

    private void DismissProjectPalette(object? sender, RoutedEventArgs args)
    {
        if (!_pickingFolder)
            Workspace?.CloseOverlayCommand.Execute(null);
    }

    private void FilterProjectSources(object? sender, TextChangedEventArgs? args)
    {
        var query = ProjectSourceField.Text?.Trim() ?? "";
        LocalFolderSource.IsVisible = "本地文件夹 浏览磁盘上的文件夹 Local folder Browse a folder on disk directory"
            .Contains(query, StringComparison.OrdinalIgnoreCase);
        CloneRepositorySource.IsVisible = "克隆 Git 仓库 Clone Git repository".Contains(query, StringComparison.OrdinalIgnoreCase);
        NewManagedLocalFolderSource.IsVisible = Workspace?.ManagedLocalProjectDatabasePath is not null &&
            "新建本地项目文件夹 Create new local project folder".Contains(query, StringComparison.OrdinalIgnoreCase);
        NoProjectSources.IsVisible = !LocalFolderSource.IsVisible && !CloneRepositorySource.IsVisible &&
            !NewManagedLocalFolderSource.IsVisible;
    }

    private void ShowProjectSources()
    {
        _projectClone?.Cancel();
        CloseManagedFolderForm();
        ProjectClone.IsVisible = ProjectFolders.IsVisible = ProjectBackButton.IsVisible = false;
        ProjectSources.IsVisible = true;
        ProjectPathField.Text = "";
        ClearProjectFolders();
        FilterProjectSources(this, null);
        FocusProjectInput(ProjectSourceField);
    }

    private void BackToProjectSources(object? sender, RoutedEventArgs args)
    {
        if (!_pickingFolder)
            ShowProjectSources();
    }

    private void OpenFolderBrowser(object? sender, RoutedEventArgs args)
    {
        CloseManagedFolderForm();
        ProjectSources.IsVisible = ProjectClone.IsVisible = false;
        ProjectFolders.IsVisible = ProjectBackButton.IsVisible = true;
        BrowseProjectButton.IsVisible = TopLevel.GetTopLevel(this)?.StorageProvider.CanPickFolder == true;
        SetProjectPath(MainWindowViewModel.ProjectBrowserHome);
    }

    private void OpenCloneRepository(object? sender, RoutedEventArgs args)
    {
        CloseManagedFolderForm();
        ProjectSources.IsVisible = ProjectFolders.IsVisible = false;
        ProjectClone.IsVisible = ProjectBackButton.IsVisible = true;
        CloneRepositoryInput.Text = CloneDestinationInput.Text = CloneRepositoryProgress.Text = "";
        CloneRepositoryError.IsVisible = false;
        FocusProjectInput(CloneRepositoryInput);
    }

    private void CancelProjectClone(object? sender, RoutedEventArgs args) => _projectClone?.Cancel();

    private const string CloneReviewHint = "请核对 GitHub 地址，再点击克隆。";
    private const string CloneBrowserReviewHint = "请核对仓库地址，再点击克隆。";

    private async void PickCloneDestination(object? sender, RoutedEventArgs args)
    {
        if (_pickingFolder || _pickingCloneDestination || _projectClone is not null ||
            Workspace is not { IsAddProjectOpen: true } workspace || !ProjectClone.IsEffectivelyVisible ||
            TopLevel.GetTopLevel(this) is not { } top) return;

        var picker = CloneDestinationChooser;
        if (picker is null)
        {
            if (top.StorageProvider is not { CanPickFolder: true } provider)
            {
                ShowClonePickerFeedback("无法打开目录选择器。");
                return;
            }
            picker = provider.OpenFolderPickerAsync;
        }

        var session = _projectSession;
        var form = _cloneForm;
        var edit = _cloneEdit;
        var source = CloneRepositoryInput.Text;
        var original = CloneDestinationInput.Text;
        bool Current() => ReferenceEquals(Workspace, workspace) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), top) && workspace.IsAddProjectOpen &&
            ProjectClone.IsEffectivelyVisible && _projectClone is null && _projectSession == session &&
            _cloneForm == form && _cloneEdit == edit && CloneRepositoryInput.Text == source &&
            CloneDestinationInput.Text == original;

        _pickingCloneDestination = true;
        BrowseCloneDestination.IsEnabled = SubmitCloneRepository.IsEnabled = false;
        try
        {
            var folders = await picker(new FolderPickerOpenOptions
            {
                Title = UiText.T("选择克隆目标文件夹"),
                AllowMultiple = false
            });
            string? path;
            try
            {
                if (!Current() || folders.Count == 0) return;
                path = folders.Count == 1 ? folders[0].TryGetLocalPath() : null;
            }
            finally
            {
                foreach (var folder in folders) folder.Dispose();
            }

            if (!Current()) return;
            if (GitProjectClone.SuggestPickedDestination(source, path) is not { } destination ||
                destination.Length > CloneDestinationInput.MaxLength)
            {
                ShowClonePickerFeedback("请输入仓库地址并选择本地目标文件夹。");
                return;
            }
            // Setting the suggestion never submits the clone or registers a project.
            CloneRepositoryError.IsVisible = false;
            if (!Current()) return;
            CloneDestinationInput.Text = destination;
            // By contract a trailing separator marks the already named picked
            // directory. Keep the draft editable but explain the unchanged no-overwrite rule.
            if (Path.EndsInDirectorySeparator(destination) && ReferenceEquals(Workspace, workspace) &&
                workspace.IsAddProjectOpen && _projectSession == session && _cloneForm == form &&
                CloneDestinationInput.Text == destination && CloneRepositoryInput.Text == source)
                ShowClonePickerFeedback("请选择尚不存在的本地目标文件夹。");
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (Current()) ShowClonePickerFeedback("无法打开目录选择器。");
        }
        finally
        {
            _pickingCloneDestination = false;
            BrowseCloneDestination.IsEnabled = true;
            if (_projectClone is null) SubmitCloneRepository.IsEnabled = true;
        }
    }

    private void ShowClonePickerFeedback(string message)
    {
        CloneRepositoryError.Text = UiText.T(message);
        CloneRepositoryError.IsVisible = true;
    }

    private async void SubmitProjectClone(object? sender, RoutedEventArgs args)
    {
        if (_pickingCloneDestination || _projectClone is not null || Workspace is not { IsAddProjectOpen: true } workspace ||
            !ProjectClone.IsEffectivelyVisible) return;
        // Show the resolved host before allocating an operation. The next click reads
        // the current fields afresh, through the ordinary source and destination checks.
        var shorthand = GitProjectClone.ExpandGitHubShorthand(CloneRepositoryInput.Text);
        var page = shorthand is null ? GitProjectClone.SuggestRepositoryUrlFromBrowser(CloneRepositoryInput.Text) : null;
        var azure = shorthand is null && page is null ?
            GitProjectClone.SuggestHttpsFromAzureScp(CloneRepositoryInput.Text) : null;
        if ((shorthand ?? page ?? azure) is { } url && url.Length <= CloneRepositoryInput.MaxLength)
        {
            CloneRepositoryInput.Text = url;
            CloneRepositoryInput.CaretIndex = 0;
            CloneRepositoryError.IsVisible = false;
            CloneRepositoryProgress.Text = UiText.T(shorthand is null ? CloneBrowserReviewHint : CloneReviewHint);
            CloneRepositoryInput.Focus();
            return;
        }

        var session = _projectSession;
        using var owner = new CancellationTokenSource();
        _projectClone = owner;
        SubmitCloneRepository.IsEnabled = CloneRepositoryInput.IsEnabled = CloneDestinationInput.IsEnabled = false;
        CancelCloneRepository.IsVisible = true;
        CloneRepositoryError.IsVisible = false;
        CloneRepositoryProgress.Text = "";
        bool IsCurrent() => ReferenceEquals(owner, _projectClone) && Workspace == workspace &&
            workspace.IsAddProjectOpen && ProjectClone.IsEffectivelyVisible && session == _projectSession;
        var progress = new Progress<GitCloneProgress>(update =>
        {
            if (!IsCurrent() || owner.IsCancellationRequested) return;
            CloneRepositoryProgress.Text = update is { Stage: "receiving", Percent: int percent }
                ? string.Format(UiText.T("正在接收对象：{0}%"), percent) + (update.Detail is { } detail ? " · " + detail : "")
                : UiText.T("正在统计 Git 对象…");
        });
        try
        {
            var result = await GitProjectClone.RunAsync(CloneRepositoryInput.Text?.Trim() ?? "",
                CloneDestinationInput.Text?.Trim() ?? "", progress, owner.Token);
            if (!IsCurrent() || owner.IsCancellationRequested) return;
            var error = result.Error;
            if (result.Directory is { } checkout)
                error = await workspace.AddLocalProjectAsync(checkout,
                    () => IsCurrent() && !owner.IsCancellationRequested);
            if (error is not null && IsCurrent())
            {
                CloneRepositoryError.Text = UiText.T(error);
                CloneRepositoryError.IsVisible = true;
            }
        }
        catch (OperationCanceledException)
        {
            if (IsCurrent()) CloneRepositoryProgress.Text = UiText.T("克隆已取消。");
        }
        finally
        {
            if (ReferenceEquals(owner, _projectClone))
            {
                _projectClone = null;
                CancelCloneRepository.IsVisible = false;
                SubmitCloneRepository.IsEnabled = CloneRepositoryInput.IsEnabled = CloneDestinationInput.IsEnabled = true;
            }
        }
    }

    private void FocusProjectInput(TextBox field)
    {
        var session = _projectSession;
        Dispatcher.UIThread.Post(() =>
        {
            if (session == _projectSession && field.IsEffectivelyVisible && !_pickingFolder)
                field.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void SetProjectPath(string directory)
    {
        var text = directory.Length == 0 || Path.EndsInDirectorySeparator(directory)
            ? directory : directory + Path.DirectorySeparatorChar;
        if (ProjectPathField.Text != text)
            ClearProjectFolders();
        ProjectPathField.Text = text;
        ProjectPathField.CaretIndex = text.Length;
        FocusProjectInput(ProjectPathField);
    }

    private async void PasteProjectPath(object? sender, RoutedEventArgs args)
    {
        if (args is not PastingFromClipboardEventArgs { Clipboard: { } clipboard } ||
            Workspace is not { IsAddProjectOpen: true } workspace || !ProjectFolders.IsEffectivelyVisible)
            return;
        args.Handled = true;
        var field = ProjectPathField;
        var session = _projectSession;
        var query = _folderQuery;
        var original = field.Text ?? "";
        var start = Math.Min(field.SelectionStart, field.SelectionEnd);
        var end = Math.Max(field.SelectionStart, field.SelectionEnd);
        string? clipboardText;
        try { clipboardText = await clipboard.TryGetTextAsync(); }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { return; }
        if (string.IsNullOrEmpty(clipboardText) || clipboardText.Length > 32768 ||
            clipboardText.Any(char.IsControl) || session != _projectSession || query != _folderQuery ||
            Workspace != workspace || !ProjectFolders.IsEffectivelyVisible || !field.IsKeyboardFocusWithin ||
            original != (field.Text ?? "") || start != Math.Min(field.SelectionStart, field.SelectionEnd) ||
            end != Math.Max(field.SelectionStart, field.SelectionEnd) || start < 0 || end > original.Length)
            return;

        var path = WorkspaceFolderPaste.FullPath(clipboardText);
        if (path is not null && ((start == 0 && end == original.Length) ||
            (start == original.Length && Path.EndsInDirectorySeparator(original))))
        {
            field.SelectionStart = 0;
            field.SelectionEnd = original.Length;
            field.SelectedText = path;
        }
        else if (!WorkspaceFolderPaste.IsNetwork(clipboardText.Trim().Trim('"', '\'').TrimStart()))
            field.SelectedText = clipboardText;
    }

    private void ClearProjectFolders()
    {
        _folderQuery++;
        _folderPrefixSnapshot = null;
        ProjectFolderList.ItemsSource = null;
        ShowProjectFeedback(null);
    }

    private async void RefreshProjectFolders(object? sender, TextChangedEventArgs args)
    {
        if (!ProjectPalette.IsVisible || !ProjectFolders.IsVisible || Workspace is not { } workspace)
            return;

        ClearProjectFolders();
        var query = _folderQuery;
        var session = _projectSession;
        var rawText = ProjectPathField.Text ?? "";
        var text = rawText.Trim();
        if (workspace.ResolveProjectDirectory(text) is not { } path)
            return;
        var browseChildren = text is "." or ".." or "~" || Path.EndsInDirectorySeparator(text);
        var directory = browseChildren ? path : Path.GetDirectoryName(path);
        var prefix = browseChildren ? "" : Path.GetFileName(path);
        if (directory is null)
            return;

        await Task.Delay(100);
        if (query != _folderQuery)
            return;
        var folders = await Task.Run(() => ReadProjectFolders(directory, prefix));
        if (query == _folderQuery && session == _projectSession && ReferenceEquals(Workspace, workspace) &&
            ProjectPalette.IsVisible && ProjectFolders.IsVisible && ProjectPathField.Text == rawText)
        {
            if (!browseChildren && rawText == text)
                _folderPrefixSnapshot = new(workspace, session, query, text, directory, prefix, folders);
            ProjectFolderList.ItemsSource = folders;
        }
    }

    private static ProjectFolderChoice[] ReadProjectFolders(string directory, string prefix)
    {
        try
        {
            var needle = prefix.EnumerateRunes().Select(Rune.ToUpperInvariant).ToArray();
            var folders = new DirectoryInfo(directory).EnumerateDirectories()
                .Select(folder => (Folder: folder, Score: ScoreFolderName(folder.Name, prefix, needle)))
                .Where(hit => hit.Score is not null)
                .OrderBy(hit => hit.Score)
                .ThenBy(hit => hit.Folder.Name, StringComparer.OrdinalIgnoreCase)
                .Select(hit => new ProjectFolderChoice(hit.Folder.FullName, hit.Folder.Name, "FolderIcon")
                {
                    IsLiteralPrefix = hit.Folder.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                }).ToList();
            if (prefix.Length == 0 && Directory.GetParent(directory) is { } parent)
                folders.Insert(0, new ProjectFolderChoice(parent.FullName, UiText.T("上一级目录"), "UpIcon"));
            return folders.ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // Score only already-enumerated sibling names; the typed parent is never
    // inferred from a fuzzy match. Existing ordinal case comparison is kept.
    private static int? ScoreFolderName(string name, string prefix, Rune[] needle)
    {
        if (prefix.Length == 0 || name.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return 0;
        var lengthPenalty = Math.Clamp(name.Length - prefix.Length, 0, 64);
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return 1_000 + lengthPenalty;
        // Explicit hidden-directory prefixes are literal in the existing
        // sibling listing. Do not admit ordinary names (or hidden non-prefix
        // names) by substring/subsequence when the user typed a leading dot.
        // Ordinary fuzzy input and separator/parent browsing are unchanged.
        if (prefix[0] == '.' || name[0] == '.') return null;

        var match = name.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < name.Length - prefix.Length; i++)
            if (name[i] is ' ' or '-' or '_' or '.' &&
                name.AsSpan(i + 1).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return 2_000 + (i + 1) * 2 + lengthPenalty;
        if (match >= 0) return 3_000 + match * 2 + lengthPenalty;

        int position = 0, first = 0, previousEnd = 0, matched = 0, gaps = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            var end = position + rune.Utf16SequenceLength;
            if (Rune.ToUpperInvariant(rune) == needle[matched])
            {
                if (matched == 0) first = position;
                else gaps += position - previousEnd;
                previousEnd = end;
                if (++matched == needle.Length)
                    return 4_000 + first * 2 + gaps * 3 + (end - first - prefix.Length) + lengthPenalty;
            }
            position = end;
        }
        return null;
    }

    private void OpenFolderRow(object? sender, PointerReleasedEventArgs args)
    {
        if (_pickingFolder || args.InitialPressMouseButton != MouseButton.Left || args.Source is not Control source ||
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.Content is not ProjectFolderChoice folder)
            return;

        SetProjectPath(folder.Path);
        args.Handled = true;
    }

    private void HandleProjectKeys(object? sender, KeyEventArgs args)
    {
        var input = ProjectManagedFolder.IsVisible ? ManagedFolderNameInput :
            ProjectFolders.IsVisible ? ProjectPathField : ProjectSourceField;
        if (_pickingFolder || input.IsFocused && input.GetVisualDescendants().OfType<TextPresenter>()
                .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText)))
            return;

        var submitModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.Key == Key.Enter && args.KeyModifiers == submitModifier && ProjectFolders.IsVisible)
        {
            SubmitProjectPath(this, args);
            args.Handled = true;
            return;
        }
        if (args.KeyModifiers != KeyModifiers.None)
            return;

        if (args.Key == Key.Escape)
            DismissProjectPalette(this, args);
        else if (ProjectSourceField.IsFocused && args.Key == Key.Enter && LocalFolderSource.IsVisible)
            OpenFolderBrowser(this, args);
        else if (!ProjectPathField.IsFocused)
            return;
        else if (args.Key == Key.Enter)
        {
            if (ProjectFolderList.SelectedItem is ProjectFolderChoice folder)
                SetProjectPath(folder.Path);
            else
                SubmitProjectPath(this, args);
        }
        else if (args.Key is Key.Up or Key.Down && ProjectFolderList.ItemCount > 0)
        {
            var index = ProjectFolderList.SelectedIndex;
            ProjectFolderList.SelectedIndex = args.Key == Key.Up && index < 0
                ? ProjectFolderList.ItemCount - 1
                : Math.Clamp(index + (args.Key == Key.Up ? -1 : 1), -1, ProjectFolderList.ItemCount - 1);
            if (ProjectFolderList.SelectedIndex >= 0)
                ProjectFolderList.ScrollIntoView(ProjectFolderList.SelectedIndex);
        }
        else if (args.Key == Key.Tab && CompleteProjectPath() is { } path)
            SetProjectPath(path);
        else if (args.Key == Key.Tab && CompleteProjectFolderPrefix() is { } text)
        {
            // Unlike selecting a directory, completing a prefix must not append a separator.
            ProjectPathField.Text = text;
            ProjectPathField.CaretIndex = text.Length;
        }
        else if (args.Key == Key.Back && string.IsNullOrEmpty(ProjectPathField.Text))
            ShowProjectSources();
        else
            return;

        args.Handled = true;
    }

    private string? CompleteProjectPath()
    {
        if (ProjectFolderList.SelectedItem is ProjectFolderChoice selected)
            return selected.IsLiteralPrefix ? selected.Path : null;
        if (ProjectFolderList.ItemsSource is not ProjectFolderChoice[] items) return null;
        ProjectFolderChoice? onlyLiteral = null;
        foreach (var item in items)
        {
            if (!item.IsLiteralPrefix) continue;
            if (onlyLiteral is not null) return null;
            onlyLiteral = item;
        }
        return onlyLiteral is { Icon: "FolderIcon" } ? onlyLiteral.Path : null;
    }

    private string? CompleteProjectFolderPrefix()
    {
        if (_folderPrefixSnapshot is not { } snapshot || snapshot.Session != _projectSession ||
            snapshot.Query != _folderQuery || !ReferenceEquals(snapshot.Owner, Workspace) ||
            !ProjectPalette.IsEffectivelyVisible || !ProjectFolders.IsEffectivelyVisible ||
            !snapshot.Owner.IsAddProjectOpen || ProjectFolderList.SelectedItem is not null ||
            !ReferenceEquals(ProjectFolderList.ItemsSource, snapshot.Rows) ||
            ProjectPathField.Text != snapshot.Text || ProjectPathField.CaretIndex != snapshot.Text.Length ||
            ProjectPathField.SelectionStart != ProjectPathField.SelectionEnd) return null;

        var (text, directory, prefix) = (snapshot.Text, snapshot.Directory, snapshot.Prefix);
        var rows = snapshot.Rows.Where(row => row.IsLiteralPrefix)
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!prefix.All(char.IsAscii) || rows.Any(row => !row.Name.All(char.IsAscii)))
            return CompleteUnicodeProjectFolderPrefix(text, directory, prefix, rows);

        // Only extend an existing absolute typed basename. Do not normalize or substitute its parent.
        if (rows.Length < 2 || prefix.Length == 0 || !prefix.All(char.IsAsciiLetter) ||
            !Path.IsPathFullyQualified(text) || !text.All(char.IsAscii) ||
            !text.EndsWith(prefix, StringComparison.Ordinal) ||
            !string.Equals(Path.GetDirectoryName(text), directory, StringComparison.Ordinal)) return null;

        var first = rows[0].Name;
        var length = first.Length;
        foreach (var row in rows)
        {
            if (row.Icon != "FolderIcon" || !row.Name.All(char.IsAscii) ||
                !row.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetDirectoryName(row.Path), directory, StringComparison.Ordinal)) return null;
            length = Math.Min(length, row.Name.Length);
            var i = 0;
            // A shared exact spelling prevents choosing between case-distinct sibling names.
            while (i < length && first[i] == row.Name[i]) i++;
            length = i;
            if (length <= prefix.Length) return null;
        }

        var common = first[..length];
        if (!common.All(char.IsAsciiLetter)) return null;
        return text[..^prefix.Length] + common;
    }

    private static string? CompleteUnicodeProjectFolderPrefix(
        string text, string directory, string prefix, ProjectFolderChoice[] rows)
    {
        if (rows.Length < 2 || !IsLiteralUnicodeFolderName(prefix) || !Path.IsPathFullyQualified(text) ||
            !text.EndsWith(prefix, StringComparison.Ordinal) ||
            !text[..^prefix.Length].All(c => char.IsAscii(c) && !char.IsControl(c)) ||
            !string.Equals(Path.GetDirectoryName(text), directory, StringComparison.Ordinal))
            return null;

        var first = rows[0].Name;
        var boundaries = new HashSet<int>();
        var commonLength = first.Length;
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index];
            if (row.Icon != "FolderIcon" || !IsLiteralUnicodeFolderName(row.Name) ||
                !row.Name.StartsWith(prefix, StringComparison.Ordinal) ||
                !string.Equals(Path.GetFileName(row.Path), row.Name, StringComparison.Ordinal) ||
                !string.Equals(Path.GetDirectoryName(row.Path), directory, StringComparison.Ordinal))
                return null;

            var starts = StringInfo.ParseCombiningCharacters(row.Name);
            if (row.Name.Length != prefix.Length && Array.BinarySearch(starts, prefix.Length) < 0)
                return null;

            commonLength = Math.Min(commonLength, row.Name.Length);
            var matching = prefix.Length;
            while (matching < commonLength && first[matching] == row.Name[matching])
                matching++;
            commonLength = matching;
            if (commonLength <= prefix.Length)
                return null;

            if (index == 0)
            {
                foreach (var start in starts)
                    if (start > prefix.Length) boundaries.Add(start);
                boundaries.Add(first.Length);
            }
            else
            {
                boundaries.RemoveWhere(end => end > commonLength ||
                    end != row.Name.Length && Array.BinarySearch(starts, end) < 0);
                if (boundaries.Count == 0)
                    return null;
            }
        }

        var common = first[..boundaries.Max()];
        return common.All(char.IsAscii) || !IsLiteralUnicodeFolderName(common)
            ? null : text[..^prefix.Length] + common;
    }

    private static bool IsLiteralUnicodeFolderName(string value)
    {
        const int MaximumNameLength = 1024;
        if (value.Length is 0 or > MaximumNameLength || value is "." or ".." ||
            value != value.Trim() || value.EndsWith('.') || value.IndexOfAny(['/', '\\', ':']) >= 0)
            return false;

        var remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return false;
            remaining = remaining[consumed..];
        }
        // Never choose a filesystem spelling by folding case or canonical equivalents.
        return value.IsNormalized(NormalizationForm.FormC);
    }

    private void SubmitProjectPath(object? sender, RoutedEventArgs args)
    {
        if (!_pickingFolder)
            AddProject(ProjectPathField.Text?.Trim() ?? "", fromText: true);
    }

    private bool _addingLocalProject;

    private async void AddProject(string path, bool fromText = false)
    {
        if (_addingLocalProject || Workspace is not { IsAddProjectOpen: true } workspace)
            return;

        var session = _projectSession;
        var retired = false;
        // A later edit revokes a text submission even if the user restores
        // its original spelling before the inspection finishes.
        void OriginTextChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TextBox.TextProperty) retired = true;
        }
        bool IsCurrent()
        {
            // A closed/replaced picker can also complete with null. Remember
            // that retirement across the await rather than treating it as success.
            if (Workspace != workspace || !workspace.IsAddProjectOpen || !ProjectFolders.IsEffectivelyVisible ||
                session != _projectSession ||
                fromText && !string.Equals(ProjectPathField.Text?.Trim(), path, StringComparison.Ordinal))
                retired = true;
            return !retired;
        }
        string? feedback;
        _addingLocalProject = true;
        if (fromText) ProjectPathField.PropertyChanged += OriginTextChanged;
        try { feedback = await workspace.AddLocalProjectAsync(path, IsCurrent); }
        catch (OperationCanceledException) { return; }
        finally
        {
            if (fromText) ProjectPathField.PropertyChanged -= OriginTextChanged;
            _addingLocalProject = false;
        }
        if (retired || feedback is not null && !IsCurrent()) return;
        if (feedback is null)
        {
            var visit = workspace.ComposerDraftVisit;
            var context = workspace.ComposerContextId;
            var window = TopLevel.GetTopLevel(this) as MainWindow;
            Dispatcher.UIThread.Post(() =>
            {
                if (window is { IsActive: true } && ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
                    ReferenceEquals(Workspace, workspace) && ReferenceEquals(window.DataContext, workspace) &&
                    visit == workspace.ComposerDraftVisit && context == workspace.ComposerContextId && !workspace.IsOverlayOpen)
                    window.FindControl<Composer>("ChatComposer")?.FocusEditor();
            }, DispatcherPriority.Loaded);
            return;
        }

        ShowProjectFeedback(feedback);
        FocusProjectInput(ProjectPathField);
    }

    private void ShowProjectFeedback(string? feedback)
    {
        ProjectFolderFeedback.Text = feedback is null ? "" : UiText.T(feedback);
        ProjectFolderFeedback.IsVisible = feedback is not null;
    }

    private async void BrowseFolder(object? sender, RoutedEventArgs args)
    {
        if (_pickingFolder || _pickingCloneDestination || Workspace is not { IsAddProjectOpen: true } workspace ||
            TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
            return;

        var session = _projectSession;
        _pickingFolder = true;
        BrowseProjectButton.IsEnabled = false;
        string? folder = null;
        string? feedback = null;
        try
        {
            var location = workspace.ResolveProjectDirectory(ProjectPathField.Text?.Trim() ?? "");
            if (location is not null && !Directory.Exists(location))
                location = Path.GetDirectoryName(location);
            using var start = location is not null ? await storage.TryGetFolderFromPathAsync(location) : null;
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiText.T("选择项目文件夹"),
                SuggestedStartLocation = start,
                AllowMultiple = false
            });
            using var selected = folders.FirstOrDefault();
            folder = selected?.TryGetLocalPath();
            if (selected is not null && folder is null)
                feedback = "请选择一个现有的本地文件夹。";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            feedback = "无法打开目录选择器。";
        }
        finally
        {
            _pickingFolder = false;
            BrowseProjectButton.IsEnabled = true;
        }

        if (session != _projectSession || !workspace.IsAddProjectOpen)
            return;
        if (folder is not null)
            AddProject(folder);
        else
        {
            if (feedback is not null)
                ShowProjectFeedback(feedback);
            FocusProjectInput(ProjectPathField);
        }
    }
}
