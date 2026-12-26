using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Lifecycle;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class FileTreeReloadOwner(string root, string project, long visit, CancellationTokenSource lifetime)
    {
        public string Root { get; } = root;
        public string Project { get; } = project;
        public long Visit { get; } = visit;
        public CancellationTokenSource Lifetime { get; } = lifetime;
        public CancellationToken Token { get; } = lifetime.Token;
        public LocalFileTreeReadSequence Sequence { get; } = new();
        public bool HasSnapshot { get; set; }
    }

    private FileTreeReloadOwner? _fileTreeReload;
    [ObservableProperty] private bool _isFileTreeRefreshOverBudget;

    private bool OwnsFileTreeReload(FileTreeReloadOwner owner) =>
        !owner.Token.IsCancellationRequested && !IsOrchestrationClosing && !IsStaticPreview &&
        ReferenceEquals(_fileTreeReload, owner) && CurrentProject is { IsRemote: false } project &&
        project.Id == owner.Project && ComposerDraftVisit == owner.Visit &&
        string.Equals(InspectorWorkingDirectory, owner.Root, StringComparison.Ordinal);

    private void EnsureLocalFileTreeLoaded(string root, string project, bool forceRefresh)
    {
        if (IsOrchestrationClosing || _hostLifetime.IsCancellationRequested) return;
        if (_fileTreeReload is not { } owner || !OwnsFileTreeReload(owner))
        {
            CancelFileTreeReload();
            CancelFileTreeDecoration();
            SelectFileTreeNode(null);
            _fileTreeRoots.Clear();
            _fileTreeLoadedRoot = root;
            _fileTreeLoadedProjectId = project;
            owner = new(root, project, ComposerDraftVisit, CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token));
            _fileTreeReload = owner;
            RebuildVisibleFileTree();
        }

        if (forceRefresh || !owner.HasSnapshot && !owner.Sequence.IsPending)
            RequestFileTreeReload(owner);
    }

    private void CancelFileTreeReload()
    {
        RetireFileTreeDirectoryLoads();
        IsFileTreeRefreshOverBudget = false;
        var previous = Interlocked.Exchange(ref _fileTreeReload, null);
        if (previous is null) return;
        try { _ = BackgroundCancellation.Request(previous.Lifetime); }
        finally { previous.Lifetime.Dispose(); }
    }

    private void RefreshFilesAfterOwnedLocalEdit(string threadId, string projectId, string checkout)
    {
        if (!IsRightPanelOpen || !IsFilesTab || !IsFileTreeVisible || IsFileContentSearchMode || IsImportedPreview ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || project.Id != projectId ||
            ActiveThread is not { ImportedConversation: null, LocalSideChatParentId: null } thread ||
            thread.ThreadId != threadId || thread.ProjectId != projectId ||
            _fileTreeReload is not { } owner || !OwnsFileTreeReload(owner) ||
            !ProjectWorkspace.PathComparer.Equals(checkout, owner.Root)) return;

        // A mutation is an invalidation, not a file route. The normal bounded
        // scan reuses the previously admitted root and loaded directory set.
        RequestFileTreeReload(owner);
    }

    private void RequestFileTreeReload(FileTreeReloadOwner owner)
    {
        if (OwnsFileTreeReload(owner) && owner.Sequence.Request() is var read && read != 0)
            _ = ScanFileTreeAsync(owner, read);
    }

    private async Task ScanFileTreeAsync(FileTreeReloadOwner owner, long read)
    {
        try
        {
            var loaded = CaptureLoadedFileTreeFolders().Keys.ToHashSet(StringComparer.Ordinal);
            var result = await Task.Run(async () =>
            {
                var listings = LocalFileTreeListing.ReadForRefresh(owner.Root, loaded, owner.Token);
                var ignoredNames = await LocalFileTreeListing.ReadTopLevelIgnoreNamesAsync(owner.Root, owner.Token)
                    .ConfigureAwait(false);
                return (listings, ignoredNames, hasGitMarker: HasLocalGitMarker(owner.Root));
            }, owner.Token).ConfigureAwait(false);
            if (owner.Token.IsCancellationRequested || IsOrchestrationClosing) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!OwnsFileTreeReload(owner)) return;
                var (publish, next) = owner.Sequence.Complete(read);
                if (next != 0)
                    _ = ScanFileTreeAsync(owner, next);
                else if (publish)
                {
                    IsFileTreeRefreshOverBudget = result.listings.HasOverBudgetLoadedDirectory;
                    if (!IsFileTreeRefreshOverBudget)
                        ApplyFileTreeReload(owner, result.listings.Listings, result.ignoredNames, result.hasGitMarker);
                    else if (!string.IsNullOrWhiteSpace(FileTreeSearchQuery))
                        RefreshOwnedFilenameSearch(owner);
                }
            });
        }
        catch (OperationCanceledException) when (owner.Token.IsCancellationRequested) { }
    }

    private void RefreshOwnedFilenameSearch(FileTreeReloadOwner owner)
    {
        if (!OwnsFileTreeReload(owner) || string.IsNullOrWhiteSpace(FileTreeSearchQuery)) return;
        HashSet<string> directories = new(StringComparer.Ordinal);
        // At most the previous bounded set of visible authorized file hits.
        // Their ancestors only affect queue order after normal fresh admission.
        foreach (var row in VisibleFileTreeNodes.Where(node => node.IsNameSearchResult &&
            !node.IsDirectory && node.MayOpenFromFilenameSearch).Take(80))
        {
            var relative = row.RelativePath.Replace(Path.DirectorySeparatorChar, '/');
            var slash = relative.LastIndexOf('/');
            while (slash > 0)
            {
                directories.Add(relative[..slash]);
                slash = relative.LastIndexOf('/', slash - 1);
            }
        }
        ApplyFilenameSearch(FileTreeSearchQuery, directories);
    }

    private Dictionary<string, bool> CaptureLoadedFileTreeFolders()
    {
        Dictionary<string, bool> states = new(StringComparer.Ordinal);
        Remember(_fileTreeRoots);
        return states;

        void Remember(IReadOnlyList<FileTreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (!node.IsDirectory || !node.ChildrenLoaded) continue;
                states.TryAdd(node.RelativePath, node.IsExpanded);
                Remember(node.Children);
            }
        }
    }

    private void ApplyFileTreeReload(FileTreeReloadOwner owner,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> listings, HashSet<string> ignoredNames, bool hasGitMarker)
    {
        // A nested dispatcher pump may complete another read while a range
        // notification is in flight. Re-request a fresh snapshot after the
        // event rather than publishing this delayed listing.
        if (DeferFileTreeRangeMutation(() =>
            { if (OwnsFileTreeReload(owner) && !owner.Sequence.IsPending) RequestFileTreeReload(owner); })) return;
        var directoryReadsIdle = _fileTreeDirectoryLoads.Count == 0;
        RetireFileTreeDirectoryLoads();
        if (TryApplyOwnedFileTreeDelta(owner, listings, ignoredNames, hasGitMarker, directoryReadsIdle)) return;

        var current = CaptureLoadedFileTreeFolders();
        var failed = CaptureFailedFileTreeFolders();
        CancelFileTreeDecoration();
        _gitignoreNames = ignoredNames;
        if (hasGitMarker)
            _fileTreeDecorationLifetime = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);

        owner.HasSnapshot = listings.ContainsKey("");
        _fileTreeRoots.Clear();
        _fileTreeRoots.AddRange(ProjectRows("", owner.Root, 0));
        if (string.IsNullOrWhiteSpace(FileTreeSearchQuery))
            RebuildVisibleFileTree();
        else
            RefreshOwnedFilenameSearch(owner);

        List<FileTreeNode> ProjectRows(string relative, string full, int depth)
        {
            if (!listings.TryGetValue(relative, out var entries)) return [];
            List<FileTreeNode> rows = new(entries.Count);
            foreach (var entry in entries)
            {
                var node = CreateUnfilteredFileTreeNode(entry.Name, entry.FullPath, entry.RelativePath, entry.IsDirectory, depth);
                if (entry.IsDirectory && current.TryGetValue(entry.RelativePath, out var expanded) &&
                    listings.ContainsKey(entry.RelativePath))
                {
                    node.ChildrenLoaded = true;
                    node.IsExpanded = expanded;
                    node.Children.AddRange(ProjectRows(entry.RelativePath, entry.FullPath, depth + 1));
                }
                else if (entry.IsDirectory && failed.TryGetValue(entry.RelativePath, out var failedExpanded))
                {
                    node.HasDirectoryLoadError = true;
                    node.IsExpanded = failedExpanded;
                }
                rows.Add(node);
            }
            RequestFileTreeDecoration(owner.Root, full, rows);
            return rows;
        }
    }
}
