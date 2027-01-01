using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Lifecycle;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class FileTreeNode : ObservableObject
{
    public string Name { get; }
    public string FullPath { get; }
    public string RelativePath { get; }
    public bool IsDirectory { get; }
    public int Depth { get; }
    public string SearchDisplayPath { get; }
    public bool IsNameSearchResult { get; }
    public IReadOnlyList<int> NameMatchIndices { get; }
    public IReadOnlyList<int> PathMatchIndices { get; }
    public string AccessibleName => IsDirectoryLoading
        ? $"{Name} — {UiText.T("正在加载文件夹…")}"
        : HasDirectoryLoadError
        ? $"{Name} — {UiText.T("目录暂不可用")}"
        : IsNameSearchResult ? SearchDisplayPath : Name;

    private bool _isDirectoryLoading;
    public bool IsDirectoryLoading
    {
        get => _isDirectoryLoading;
        internal set
        {
            if (SetProperty(ref _isDirectoryLoading, value))
                OnPropertyChanged(nameof(AccessibleName));
        }
    }

    private bool _hasDirectoryLoadError;
    public bool HasDirectoryLoadError
    {
        get => _hasDirectoryLoadError;
        internal set
        {
            if (SetProperty(ref _hasDirectoryLoadError, value))
                OnPropertyChanged(nameof(AccessibleName));
        }
    }
    private bool _isDimmed;
    public bool IsDimmed
    {
        get => _isDimmed;
        internal set
        {
            if (SetProperty(ref _isDimmed, value))
                OnPropertyChanged(nameof(LabelOpacity));
        }
    }
    public string IconKey { get; }
    public string FileBadge { get; }
    public IBrush? AccentBrush { get; }

    public Thickness RowPadding => new(Depth * 16 + 8, 0, 8, 0);
    public double LabelOpacity => IsDimmed ? 0.48 : 1.0;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isSearchKeyboardActive;

    internal bool MayOpenFromFilenameSearch;
    internal bool ChildrenLoaded;
    internal List<FileTreeNode> Children { get; } = [];

    public FileTreeNode(string name, string fullPath, string relativePath, bool isDirectory, int depth, bool isDimmed,
        ProjectFileNameSearch? search = null, string? searchDisplayPath = null)
    {
        Name = name;
        FullPath = fullPath;
        RelativePath = relativePath;
        IsDirectory = isDirectory;
        Depth = depth;
        IsDimmed = isDimmed;
        IsNameSearchResult = search is not null;
        SearchDisplayPath = searchDisplayPath ?? name;
        NameMatchIndices = search is not null && name.Length <= 1024 ? search.FindMatchIndices(name) ?? [] : [];
        PathMatchIndices = search is not null && SearchDisplayPath.Length <= 4095
            ? search.FindMatchIndices(SearchDisplayPath) ?? [] : [];
        (IconKey, FileBadge, AccentBrush) = ResolveVisual(name, isDirectory);
    }

    private static (string IconKey, string Badge, IBrush? Brush) ResolveVisual(string name, bool isDirectory)
    {
        if (isDirectory) return ("ChevronIcon", "", null);
        var lower = name.ToLowerInvariant();
        if (lower is ".gitignore" or ".gitattributes" or ".gitmodules")
            return ("BranchIcon", "", new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#E45B38")));
        var ext = Path.GetExtension(lower);
        return ext switch
        {
            ".md" or ".markdown" => ("FileIcon", "", new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#16A34A"))),
            ".json" or ".jsonc" or ".yaml" or ".yml" or ".toml" => ("CodeIcon", "", new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#D97706"))),
            ".cs" or ".fs" or ".ts" or ".tsx" or ".js" or ".jsx" or ".py" or ".go" or ".rs" or ".axaml" or ".xaml" or ".xml" or ".csproj" or ".sln" or ".props" or ".targets"
                => ("CodeIcon", "", new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#0284C7"))),
            ".sh" or ".zsh" or ".bash" or ".ps1" or ".cmd" or ".bat" => ("TerminalIcon", "", new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#059669"))),
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg" or ".ico" or ".bmp" => ("ImageFileIcon", "", new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#9333EA"))),
            _ => ("FileIcon", "", null)
        };
    }
}

public sealed partial class MainWindowViewModel
{
    private static readonly HashSet<string> DefaultDimmedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".idea", ".vs", ".vscode", ".DS_Store", "bin", "obj", "node_modules", "TestResults", "Thumbs.db", ".venv", "__pycache__"
    };

    private readonly List<FileTreeNode> _fileTreeRoots = [];
    private FileTreeNode? _selectedFileTreeNode;
    private string _fileTreeLoadedRoot = "";
    private string? _fileTreeLoadedProjectId;
    private CancellationTokenSource? _fileTreeDecorationLifetime;
    private readonly SemaphoreSlim _fileTreeDecorationSlot = new(1, 1);
    private HashSet<string> _gitignoreNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileTreeSearchDisplayOwner _fileSearchOwner = new();

    private sealed class PendingFilenameScan(long version, string root, string raw, bool includeAncestors)
    {
        internal readonly long Version = version;
        internal readonly string Root = root;
        internal string Raw = raw;
        internal readonly string Trimmed = raw.Trim();
        internal readonly bool IncludeAncestors = includeAncestors;
        internal CancellationTokenSource? Lifetime;
    }

    private static readonly TimeSpan FilenameSearchDelay = TimeSpan.FromMilliseconds(200);
    internal Func<TimeSpan, CancellationToken, Task> WaitForFilenameSearchAsync { get; set; } =
        static (delay, token) => Task.Delay(delay, token);
    private PendingFilenameScan? _pendingFilenameScan;

    private readonly VisibleFileTreeCollection _visibleFileTreeNodes = new();
    public ObservableCollection<FileTreeNode> VisibleFileTreeNodes => _visibleFileTreeNodes;

    [ObservableProperty]
    private string _fileTreeSearchQuery = "";

    // Opt in to whole relative-path hits even when only the ancestor matched
    // the fuzzy query. Never change the default sparse tree-search projection.
    [ObservableProperty]
    private bool _includeAncestorFilePathMatches;

    partial void OnIncludeAncestorFilePathMatchesChanged(bool value)
    {
        if (!string.IsNullOrWhiteSpace(FileTreeSearchQuery))
            OnFileTreeSearchQueryChanged(FileTreeSearchQuery);
    }

    [ObservableProperty]
    private bool _fileTreeSearchHasMoreMatches;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileTreeSearchStatus))]
    private string _fileTreeSearchStatus = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFileTreeSearchStatus))]
    private bool _fileTreeSearchFailed;

    public bool HasFileTreeSearchStatus => !FileTreeSearchFailed && FileTreeSearchStatus.Length != 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileTreeVisible), nameof(IsFileViewerVisible))]
    private bool _isViewingInspectorFile;

    partial void OnIsViewingInspectorFileChanged(bool value)
    {
        RefreshInspectorSqliteScope();
        RefreshInspectorArchiveRasterScope();
        RefreshInspectorSvgScope();
        RefreshInspectorHtmlScope();
        RefreshInspectorWorkbookScope();
        RefreshInspectorEpubScope();
        if (value) RetireFileTreeDirectoryLoads();
        ++_fileTreeRevealViewEpoch;
        RetireFilenameKeyboardSearch();
        RefreshInspectorDocxWatch();
        RefreshObservedInspectorSource();
        RefreshWorkspaceTextCreationScope();
    }

    public bool IsFileTreeVisible => !IsViewingInspectorFile;
    public bool IsFileViewerVisible => IsViewingInspectorFile && ActiveInspectorFile is not null;

    partial void OnFileTreeSearchQueryChanged(string value) => ApplyFilenameSearch(value);

    private void ApplyFilenameSearch(string value, IReadOnlySet<string>? preferredDirectories = null)
    {
        if (DeferFileTreeRangeMutation(() =>
            { if (FileTreeSearchQuery == value) ApplyFilenameSearch(value, preferredDirectories); })) return;
        // Refuse the exact registered Linux home before rebinding or
        // scheduling a recursive scan. Other routes retain their existing
        // synchronous publication and invalid-query precedence.
        if (!IsStaticPreview && !string.IsNullOrWhiteSpace(value) &&
            InspectorWorkingDirectory is { } requestedRoot &&
            IsExactLinuxHomeFilenameSearchRoot(requestedRoot) &&
            !new ProjectFileNameSearch(value).RejectedScopedDirectoryPrefix)
        {
            RefuseHomeFilenameSearch(value, requestedRoot);
            return;
        }
        if (RebindPendingFilenameSearch(value)) return;
        RetireFileTreeDirectoryLoads();
        FileTreeSearchFailed = false;
        FileTreeSearchHasMoreMatches = false;
        FileTreeSearchStatus = "";
        ResetVisibleContents();
        var version = _fileSearchOwner.Advance();
        var previousScan = _pendingFilenameScan;
        _pendingFilenameScan = null;
        previousScan?.Lifetime?.Cancel();
        BeginFilenameKeyboardSearch(version, value, InspectorWorkingDirectory);
        if (string.IsNullOrWhiteSpace(value))
        {
            RebuildVisibleFileTree();
            return;
        }

        var query = new ProjectFileNameSearch(value);
        if (query.RejectedScopedDirectoryPrefix || IsStaticPreview && query.HasScopedDirectoryPrefix)
        {
            VisibleFileTreeNodes.Clear();
            SelectFileTreeNode(null);
            RetireFilenameKeyboardSearch();
            FileTreeSearchStatus = UiText.T("没有匹配的文件。");
            return;
        }
        var root = InspectorWorkingDirectory;
        if (IsStaticPreview)
        {
            VisibleFileTreeNodes.Clear();
            foreach (var file in InspectorFiles.Where(f =>
                query.Matches(f.FileName) || query.Matches(f.FullPath)))
            {
                VisibleFileTreeNodes.Add(new FileTreeNode(file.FileName, file.FullPath, file.FullPath, false, 0, false, query));
            }
            RestoreVisibleFileTreeSelection();
            if (VisibleFileTreeNodes.Count == 0)
                FileTreeSearchStatus = UiText.T("没有匹配的文件。");
            return;
        }

        VisibleFileTreeNodes.Clear();
        if (!Directory.Exists(root))
        {
            SelectFileTreeNode(null);
            RetireFilenameKeyboardSearch();
            FileTreeSearchFailed = !string.IsNullOrWhiteSpace(root);
            return;
        }
        var includeAncestorMatches = IncludeAncestorFilePathMatches;
        var pending = _filenameKeyboard is not null
            ? new PendingFilenameScan(version, root, value, includeAncestorMatches) : null;
        _pendingFilenameScan = pending;
        FileTreeSearchStatus = UiText.T("正在搜索文件…");
        if (!_fileSearchOwner.IsCurrent(version)) return; // A synchronous observer may change the query.
        var ignoredNames = _gitignoreNames;
        if (pending is not null)
            _ = RunDelayedFilenameSearchAsync(pending, query, ignoredNames, preferredDirectories);
        else
            _ = Task.Run(() => SearchWorkspaceFilesAsync(root, query, ignoredNames, version, includeAncestorMatches,
                preferredDirectories: preferredDirectories));
    }

    private void RefuseHomeFilenameSearch(string value, string root)
    {
        var project = CurrentProject;
        var visit = ComposerDraftVisit;
        // Invalidate any previous display scan and keyboard authority now;
        // no filesystem scan is scheduled for this refusal.
        var version = _fileSearchOwner.Advance();
        var previousScan = _pendingFilenameScan;
        _pendingFilenameScan = null;
        previousScan?.Lifetime?.Cancel();

        bool OwnsRefusal() => _fileSearchOwner.IsCurrent(version) && FileTreeSearchQuery == value &&
            !IsStaticPreview && !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
            ReferenceEquals(CurrentProject, project) && ComposerDraftVisit == visit &&
            string.Equals(InspectorWorkingDirectory, root, StringComparison.Ordinal);

        // Like the existing filename display scan, this passive refusal
        // survives hiding/reopening Files under the same query and owner.
        // Only keyboard authority is tied to the pane's view epoch.
        if (!OwnsRefusal()) return;
        // Publish the entire refusal after the initiating TextBox source
        // update unwinds. A synchronous deselection subscriber can switch
        // projects and install a new query; doing that *inside* the old
        // binding transaction lets its stale text be pushed back afterwards.
        // Deferring only the row flag would also let a rapid clear remount
        // a selected old row with no backing selection reference.
        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsRefusal()) return;
            // Folder workers already refuse a nonempty query; their
            // synchronous IsDirectoryLoading notifications must also wait
            // until the initiating source update has finished.
            RetireFileTreeDirectoryLoads();
            if (!OwnsRefusal()) return;
            FileTreeSearchFailed = false;
            if (!OwnsRefusal()) return;
            FileTreeSearchHasMoreMatches = false;
            if (!OwnsRefusal()) return;
            FileTreeSearchStatus = "";
            if (!OwnsRefusal()) return;
            ResetVisibleContents();
            if (!OwnsRefusal()) return;
            VisibleFileTreeNodes.Clear();
            if (!OwnsRefusal()) return;
            // Release the reference before the actual synchronous row
            // notification. The callback may install another owner.
            var previousSelection = _selectedFileTreeNode;
            _selectedFileTreeNode = null;
            if (previousSelection is not null) previousSelection.IsSelected = false;
            if (!OwnsRefusal()) return;
            RetireFilenameKeyboardSearch();
            if (!OwnsRefusal()) return;
            FileTreeSearchStatus = UiText.T("无法搜索整个主目录，请选择其中的项目文件夹。");
        }, DispatcherPriority.Background);
    }

    // Lexical normalization only: no realpath, link target probing or
    // extra filesystem access. Alias/mount equivalence is not established.
    private static bool IsExactLinuxHomeFilenameSearchRoot(string root)
    {
        if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(root)) return false;
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(home)) return false;
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(home)), StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private bool OwnsPendingFilenameScan(PendingFilenameScan scan) =>
        ReferenceEquals(_pendingFilenameScan, scan) && _fileSearchOwner.IsCurrent(scan.Version) &&
        string.Equals(scan.Root, InspectorWorkingDirectory, StringComparison.Ordinal);

    private bool RebindPendingFilenameSearch(string raw)
    {
        if (_pendingFilenameScan is not { } scan || !OwnsPendingFilenameScan(scan) ||
            scan.Raw == raw || raw.Trim() != scan.Trimmed ||
            scan.IncludeAncestors != IncludeAncestorFilePathMatches) return false;
        scan.Raw = raw;
        // A pane can retire its key owner while the display scan stays alive.
        // Updating a raw query must never create or revive that keyboard owner.
        if (_filenameKeyboard is { Loading: true } keyboard && keyboard.Version == scan.Version &&
            OwnsFilenameKeyboard(keyboard)) keyboard.Query = raw;
        return true;
    }

    private async Task RunDelayedFilenameSearchAsync(PendingFilenameScan scan, ProjectFileNameSearch query,
        HashSet<string> ignoredNames, IReadOnlySet<string>? preferredDirectories)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        scan.Lifetime = lifetime;
        var token = lifetime.Token;
        try
        {
            await WaitForFilenameSearchAsync(FilenameSearchDelay, token);
            if (!await Dispatcher.UIThread.InvokeAsync(() =>
                !token.IsCancellationRequested && OwnsPendingFilenameScan(scan) && scan.Raw == FileTreeSearchQuery))
                return;
            await Task.Run(() => SearchWorkspaceFilesAsync(scan.Root, query, ignoredNames, scan.Version,
                scan.IncludeAncestors, scan, token, preferredDirectories), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            // Query replacement can cancel the source on the UI thread. Withdraw it before disposing.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                scan.Lifetime = null;
                if (ReferenceEquals(_pendingFilenameScan, scan)) _pendingFilenameScan = null;
            });
        }
    }

    private void EnsureFileTreeLoaded(bool forceRefresh = false)
    {
        // A refresh for this exact loaded owner only starts an asynchronous
        // scan; it cannot synchronously replace the visible collection.
        var canRequestOwnedScan = _fileTreeReload is { HasSnapshot: true } loaded && OwnsFileTreeReload(loaded);
        if (!canRequestOwnedScan && DeferFileTreeRangeMutation(() => EnsureFileTreeLoaded(forceRefresh))) return;
        if (IsStaticPreview)
        {
            if (!forceRefresh && _fileTreeRoots.Count > 0) return;
            _fileTreeRoots.Clear();
            foreach (var file in InspectorFiles)
                _fileTreeRoots.Add(new FileTreeNode(file.FileName, file.FullPath, file.FileName, false, 0, false));
            RebuildVisibleFileTree();
            return;
        }

        var root = InspectorWorkingDirectory;
        var project = CurrentProject;
        if (project is { IsRemote: false } && Path.IsPathFullyQualified(root))
        {
            EnsureLocalFileTreeLoaded(root, project.Id, forceRefresh);
            return;
        }

        CancelFileTreeReload();
        var sameOwner = string.Equals(_fileTreeLoadedRoot, root, StringComparison.Ordinal) &&
            _fileTreeLoadedProjectId == project?.Id;
        if (!forceRefresh && sameOwner && _fileTreeRoots.Count > 0)
            return;

        if (!sameOwner)
            SelectFileTreeNode(null);
        CancelFileTreeDecoration();
        _fileTreeLoadedRoot = root;
        _fileTreeLoadedProjectId = project?.Id;
        _fileTreeRoots.Clear();
        _gitignoreNames = new(StringComparer.OrdinalIgnoreCase);
        if (!IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested &&
            project is { IsRemote: false } && HasLocalGitMarker(root))
            _fileTreeDecorationLifetime = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);

        if (Directory.Exists(root))
            _fileTreeRoots.AddRange(EnumerateDirectoryNodes(root, root, depth: 0));

        if (string.IsNullOrWhiteSpace(FileTreeSearchQuery))
            RebuildVisibleFileTree();
        else
            OnFileTreeSearchQueryChanged(FileTreeSearchQuery);
    }

    private List<FileTreeNode> EnumerateDirectoryNodes(string root, string directory, int depth)
    {
        var nodes = new List<FileTreeNode>();
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var name = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(name) || name == ".git") continue;
                var isDir = Directory.Exists(entry);
                var rel = Path.GetRelativePath(root, entry);
                nodes.Add(CreateUnfilteredFileTreeNode(name, entry, rel, isDir, depth));
            }
        }
        catch { /* Ignore inaccessible directories */ }

        nodes.Sort((a, b) => FileTreeDisplayOrder.Compare(a.Name, a.IsDirectory, b.Name, b.IsDirectory));
        RequestFileTreeDecoration(root, directory, nodes);
        return nodes;
    }

    private FileTreeNode CreateUnfilteredFileTreeNode(string name, string full, string relative, bool directory, int depth) =>
        new(name, full, relative, directory, depth, _fileTreeDecorationLifetime is null &&
            (DefaultDimmedNames.Contains(name) || _gitignoreNames.Contains(name)));

    private void RequestFileTreeDecoration(string root, string directory, IReadOnlyList<FileTreeNode> nodes)
    {
        if (_fileTreeDecorationLifetime is { } lifetime && nodes.Count != 0)
            _ = DecorateFileTreeListingAsync(root, directory, _fileTreeLoadedProjectId!, nodes.ToArray(), lifetime);
    }

    private void CancelFileTreeDecoration()
    {
        var previous = Interlocked.Exchange(ref _fileTreeDecorationLifetime, null);
        if (previous is null) return;
        try { _ = BackgroundCancellation.Request(previous); }
        finally { previous.Dispose(); }
    }

    private static bool HasLocalGitMarker(string root)
    {
        if (!Path.IsPathFullyQualified(root)) return false;
        try
        {
            _ = File.GetAttributes(Path.Combine(root, ".git"));
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task DecorateFileTreeListingAsync(string root, string directory, string projectId,
        IReadOnlyList<FileTreeNode> nodes, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        try
        {
            await _fileTreeDecorationSlot.WaitAsync(token).ConfigureAwait(false);
            HashSet<string>? ignored;
            try
            {
                var paths = nodes.Select(node => node.RelativePath.Replace(Path.DirectorySeparatorChar, '/')).ToArray();
                ignored = await Task.Run(() => LocalFileTreeIgnoredPaths.ReadAsync(root, directory, paths, token), token)
                    .ConfigureAwait(false);
            }
            finally { _fileTreeDecorationSlot.Release(); }

            if (ignored is null || token.IsCancellationRequested || IsOrchestrationClosing) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || IsOrchestrationClosing || IsStaticPreview ||
                    !ReferenceEquals(_fileTreeDecorationLifetime, lifetime) ||
                    CurrentProject is not { IsRemote: false } project || project.Id != projectId ||
                    !string.Equals(_fileTreeLoadedRoot, root, StringComparison.Ordinal) ||
                    !string.Equals(InspectorWorkingDirectory, root, StringComparison.Ordinal))
                    return;

                foreach (var node in nodes)
                    node.IsDimmed = ignored.Contains(node.RelativePath.Replace(Path.DirectorySeparatorChar, '/'));
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void RebuildVisibleFileTree()
    {
        if (DeferFileTreeRangeMutation(RebuildVisibleFileTree)) return;
        VisibleFileTreeNodes.Clear();
        ResetVisibleContents();
        AppendNodes(_fileTreeRoots);
        RetireInvisibleFileTreeDirectoryLoads();
        RestoreVisibleFileTreeSelection();
    }

    private void RestoreVisibleFileTreeSelection()
    {
        if (_selectedFileTreeNode is not { } previous) return;
        var match = VisibleFileTreeNodes.FirstOrDefault(node =>
            node.IsDirectory == previous.IsDirectory && string.Equals(node.FullPath, previous.FullPath, StringComparison.Ordinal));
        if (!ReferenceEquals(previous, match)) SelectFileTreeNode(match);
    }

    private void AppendNodes(List<FileTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            VisibleFileTreeNodes.Add(node);
            if (node.IsDirectory && node.IsExpanded)
                AppendNodes(node.Children);
        }
    }

    private async Task SearchWorkspaceFilesAsync(string root, ProjectFileNameSearch query,
        HashSet<string> ignoredNames, long version, bool includeAncestorMatches,
        PendingFilenameScan? owner = null, CancellationToken token = default,
        IReadOnlySet<string>? preferredDirectories = null)
    {
        const int maximumMatches = 80;
        const int maximumDepth = 64;
        var count = 0;
        var truncated = false;
        var rootFailed = false;
        var roots = new List<FileTreeNode>();
        var admittedDirectories = new Dictionary<string, FileTreeNode>(StringComparer.Ordinal);
        var pending = new Queue<(string Directory, string Relative, int Depth)>();
        var previouslyVisible = new Queue<(string Directory, string Relative, int Depth)>();
        pending.Enqueue((root, "", 0));

        // Only an already-admitted local ordinary same-owner refresh can
        // reorder a newly discovered complete leaf. Keep every previous
        // result's ancestor queue and initial/scoped/ancestor searches intact.
        var ordinaryRefresh = owner is not null && preferredDirectories is { Count: > 0 } &&
            !includeAncestorMatches && !query.HasFilePathFilters && !query.HasScopedDirectoryPrefix &&
            !query.RejectedScopedDirectoryPrefix && owner.Raw.Length is > 0 and <= 128 &&
            owner.Raw.Any(char.IsAsciiLetterOrDigit) &&
            owner.Raw.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

        while ((pending.Count > 0 || previouslyVisible.Count > 0) && !truncated)
        {
            if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version)) return;
            var (directory, prefix, depth) = previouslyVisible.TryDequeue(out var earlier) ? earlier : pending.Dequeue();
            var parentMatches = !query.HasFilePathFilters && !query.HasScopedDirectoryPrefix &&
                prefix.Length != 0 && query.Matches(prefix);
            try
            {
                // Skip reparse points for traversal so a project path query
                // cannot follow directory aliases outside the active checkout.
                foreach (var entry in SearchEntries(directory, prefix))
                {
                    if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version)) return;
                    var name = Path.GetFileName(entry);
                    if (name.Length == 0 || name == ".git") continue;
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(entry); }
                    catch (IOException) { continue; }
                    catch (UnauthorizedAccessException) { continue; }
                    var isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if (isDirectory && DefaultDimmedNames.Contains(name)) continue;
                    var relative = prefix.Length == 0 ? name : prefix + "/" + name;
                    // Default tree projection keeps a matching directory
                    // sparse. Explicit path mode only relaxes that display
                    // filter for admitted files, never traversal or directory
                    // filtering, root ownership, budgets, or open authority.
                    var matches = query.HasScopedDirectoryPrefix
                        ? !isDirectory && query.MatchesScopedRelativeFile(relative)
                        : query.HasFilePathFilters
                        ? !isDirectory && (!(query.HasNegativeOnlyExtensionFilter || query.HasExactRelativeFileExclusion || query.HasExactRecursiveBasename) ||
                            (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0) &&
                            query.MatchesFilteredRelativeFile(relative)
                        : query.Matches(name) ||
                            (!parentMatches || includeAncestorMatches && !isDirectory) && query.Matches(relative);
                    if (matches)
                    {
                        if (count == maximumMatches)
                        {
                            truncated = true;
                            break;
                        }
                        if (isDirectory) AdmitDirectory(relative, depth);
                        else
                        {
                            var siblings = depth == 0 ? roots : AdmitDirectory(prefix, depth - 1).Children;
                            siblings.Add(new FileTreeNode(name, entry, Path.GetRelativePath(root, entry),
                                false, depth, IsDimmed(name), query, relative)
                            {
                                MayOpenFromFilenameSearch =
                                    (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0
                            });
                        }
                        ++count;
                    }
                    if (isDirectory && depth < maximumDepth && (attributes & FileAttributes.ReparsePoint) == 0 &&
                        query.CanScanDirectoryForScopedPrefix(relative))
                    {
                        // A same-owner refresh prioritizes bounded directory
                        // hints, never stale rows or an unchecked open path.
                        var queue = preferredDirectories?.Contains(relative) == true ? previouslyVisible : pending;
                        queue.Enqueue((entry, relative, depth + 1));
                    }
                }
            }
            catch (IOException) { if (depth == 0) rootFailed = true; }
            catch (UnauthorizedAccessException) { if (depth == 0) rootFailed = true; }
        }

        var projection = new List<FileTreeNode>();
        Flatten(roots);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version) ||
                !string.Equals(root, InspectorWorkingDirectory, StringComparison.Ordinal) ||
                owner is not null && (!OwnsPendingFilenameScan(owner) || owner.Raw != FileTreeSearchQuery)) return;
            if (DeferFileTreeRangeMutation(() =>
                { if (_fileSearchOwner.IsCurrent(version)) ApplyFilenameSearch(FileTreeSearchQuery); })) return;
            if (owner is not null && ReferenceEquals(_pendingFilenameScan, owner)) _pendingFilenameScan = null;
            VisibleFileTreeNodes.Clear();
            ResetVisibleContents();
            foreach (var item in projection) VisibleFileTreeNodes.Add(item);
            RestoreVisibleFileTreeSelection();
            FileTreeSearchHasMoreMatches = truncated;
            FileTreeSearchFailed = rootFailed;
            FileTreeSearchStatus = !rootFailed && projection.Count == 0 ? UiText.T("没有匹配的文件。") : "";
            CompleteFilenameKeyboardSearch(version, projection, rootFailed);
        });

        bool IsDimmed(string name) => DefaultDimmedNames.Contains(name) || ignoredNames.Contains(name);

        IEnumerable<string> SearchEntries(string directory, string prefix)
        {
            if (!ordinaryRefresh || prefix.Length == 0 || preferredDirectories?.Contains(prefix) != false ||
                query.Matches(prefix))
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                    yield return entry;
                yield break;
            }

            // The same existing directory enumerator supplies the bounded
            // snapshot. Only a complete ordinary file-only leaf can sort.
            // Any directory, special/inaccessible entry, overflow or read
            // failure falls back to the original encountered order without
            // restarting enumeration. No metadata can authorize file open:
            // the admission loop above still rechecks every live attribute.
            using var entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator();
            var buffered = new List<string>();
            string? overflow = null;
            Exception? readFailure = null;
            var complete = false;
            while (true)
            {
                if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version)) yield break;
                string entry;
                try
                {
                    if (!entries.MoveNext())
                    {
                        complete = true;
                        break;
                    }
                    entry = entries.Current;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    readFailure = error;
                    break;
                }
                if (buffered.Count == LocalFileTreeListing.MaximumDirectoryEntries)
                {
                    overflow = entry; // one lookahead, never a sorted partial snapshot
                    break;
                }
                buffered.Add(entry);
                var name = Path.GetFileName(entry);
                if (name.Length == 0 || name == ".git") break;
                try
                {
                    if ((File.GetAttributes(entry) &
                        (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                        break;
                }
                catch (IOException) { break; }
                catch (UnauthorizedAccessException) { break; }
            }

            if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version)) yield break;
            if (complete)
                buffered.Sort((left, right) => FileTreeDisplayOrder.Compare(
                    Path.GetFileName(left), false, Path.GetFileName(right), false));
            foreach (var entry in buffered)
            {
                if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version)) yield break;
                yield return entry;
            }
            if (readFailure is not null) throw readFailure;
            if (complete) yield break;
            if (overflow is not null)
            {
                if (token.IsCancellationRequested || !_fileSearchOwner.IsCurrent(version)) yield break;
                yield return overflow;
            }
            while (!token.IsCancellationRequested && _fileSearchOwner.IsCurrent(version) && entries.MoveNext())
                yield return entries.Current;
        }

        FileTreeNode AdmitDirectory(string relative, int depth)
        {
            if (admittedDirectories.TryGetValue(relative, out var existing)) return existing;
            var at = relative.LastIndexOf('/');
            var name = relative[(at + 1)..];
            var nativeRelative = relative.Replace('/', Path.DirectorySeparatorChar);
            var node = new FileTreeNode(name, Path.Combine(root, nativeRelative), nativeRelative, true, depth,
                IsDimmed(name), query, relative);
            admittedDirectories.Add(relative, node);
            (at < 0 ? roots : AdmitDirectory(relative[..at], depth - 1).Children).Add(node);
            return node;
        }

        void Flatten(List<FileTreeNode> siblings)
        {
            siblings.Sort((a, b) => FileTreeDisplayOrder.Compare(a.Name, a.IsDirectory, b.Name, b.IsDirectory));
            foreach (var node in siblings)
            {
                projection.Add(node);
                if (node.Children.Count == 0) continue;
                node.IsExpanded = true; // never alter the normal tree's disclosure
                Flatten(node.Children);
            }
        }
    }

    public void SelectFileTreeNode(FileTreeNode? node)
    {
        if (_selectedFileTreeNode is not null)
            _selectedFileTreeNode.IsSelected = false;
        _selectedFileTreeNode = node;
        if (_selectedFileTreeNode is not null)
            _selectedFileTreeNode.IsSelected = true;
    }

    [RelayCommand]
    private async Task ActivateFileTreeNodeAsync(FileTreeNode? node)
    {
        if (DeferFileTreeRangeMutation(() => _ = ActivateFileTreeNodeAsync(node))) return;
        if (node is null || !VisibleFileTreeNodes.Contains(node)) return;
        // Some platforms deliver a source click before dragend. Keep the tree mounted.
        if (_fileMentionDrag is { } drag && ReferenceEquals(node, drag.Source) && OwnsFileMentionDrag(drag)) return;
        SelectFileTreeNode(node);
        if (node.IsDirectory)
        {
            // Search ancestors are revealed by matching descendants, not by
            // the unfiltered expansion state controlled by the user.
            if (!string.IsNullOrWhiteSpace(FileTreeSearchQuery) ||
                _fileTreeReload is { } stale && !OwnsFileTreeReload(stale)) return;
            if (TryToggleCachedFileTreeFolder(node)) return;
            node.IsExpanded = !node.IsExpanded;
            if (node.IsExpanded && !node.ChildrenLoaded)
            {
                if (_fileTreeReload is { } owner)
                {
                    // Keep this command free to collapse immediately while
                    // the separately owned filesystem read is outstanding.
                    StartExpandedLocalFolder(owner, node);
                }
                else
                {
                    node.ChildrenLoaded = true;
                    node.Children.Clear();
                    node.Children.AddRange(EnumerateDirectoryNodes(InspectorWorkingDirectory, node.FullPath, node.Depth + 1));
                }
            }
            RebuildVisibleFileTree();
            return;
        }

        var file = CreateFileReference(node.FullPath);
        await OpenFileInRightPanelAsync(file);
    }

    [RelayCommand]
    private void RefreshFileTree()
    {
        // A same-owner visible refresh retains the user's outstanding folder
        // disclosures until the admitted listing is ready to replace them.
        if (_fileTreeReload is { } owner && _fileTreeDirectoryLoadSurface is { } surface &&
            OwnsPendingFolderRefreshSurface(owner, surface))
        {
            // Only this explicit toolbar command retries visible failed disclosures.
            // If a synchronous observer changes the surface, do not refresh its replacement.
            if (!RetryFailedExpandedFoldersOnExplicitRefresh(owner, surface)) return;
        }
        else
            RetireFileTreeDirectoryLoads();
        EnsureFileTreeLoaded(forceRefresh: true);
    }

    [RelayCommand]
    private void CollapseAllFileTreeFolders()
    {
        if (DeferFileTreeRangeMutation(CollapseAllFileTreeFolders)) return;
        static void Collapse(List<FileTreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (!node.IsDirectory) continue;
                node.IsExpanded = false;
                Collapse(node.Children);
            }
        }
        Collapse(_fileTreeRoots);
        if (string.IsNullOrWhiteSpace(FileTreeSearchQuery))
            RebuildVisibleFileTree();
    }

    [RelayCommand]
    private async Task BackToInspectorFileTreeAsync()
    {
        var request = ++_inspectorOpenFileRequest;
        var file = ActiveInspectorFile;
        var key = CaptureInspectorEditKey();
        if (file is not null && !await FlushInspectorTextBeforeCloseAsync(file)) return;
        if (request != _inspectorOpenFileRequest || file != ActiveInspectorFile ||
            key != CaptureInspectorEditKey() || !IsRightPanelOpen || !IsFilesTab)
            return;
        if (IsInspectorTextEditing) ResetInspectorTextEdit(keepDraft: true);
        ShowFileTree();
    }

    [RelayCommand]
    private void ShowFileTree()
    {
        IsViewingInspectorFile = false;
        EnsureFileTreeLoaded();
    }

    private static InlineFileReference CreateFileReference(string fullPath)
    {
        var name = Path.GetFileName(fullPath);
        var ext = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
        string sizeLabel = "";
        try
        {
            if (File.Exists(fullPath))
                sizeLabel = $"{new FileInfo(fullPath).Length:N0} B";
        }
        catch { }
        return new InlineFileReference(name, fullPath, null, sizeLabel, ext);
    }
}
