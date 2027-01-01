using System.ComponentModel;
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

    private bool OwnsPendingFolderRefreshSurface(FileTreeReloadOwner owner, object surface) =>
        OwnsFileTreeReload(owner) && ReferenceEquals(_fileTreeDirectoryLoadSurface, surface) &&
        IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsFileContentSearchMode &&
        !IsImportedPreview && string.IsNullOrWhiteSpace(FileTreeSearchQuery);

    private bool RetryFailedExpandedFoldersOnExplicitRefresh(FileTreeReloadOwner owner, object surface)
    {
        var epoch = _fileTreeDirectoryRetirementEpoch;
        var rows = VisibleFileTreeNodes.Where(row => Eligible(row)).Take(MaximumPendingFolderRows).ToArray();
        // IsDirectoryLoading notifications are synchronous. If a subscriber
        // collapses/reopens another captured row, preserve that newer intent
        // rather than starting a second read from the original click.
        HashSet<FileTreeNode> changed = new(ReferenceEqualityComparer.Instance);
        void Observe(object? sender, PropertyChangedEventArgs args)
        {
            if (sender is FileTreeNode row && args.PropertyName is nameof(FileTreeNode.IsExpanded) or
                nameof(FileTreeNode.IsDirectoryLoading) or nameof(FileTreeNode.HasDirectoryLoadError))
                changed.Add(row);
        }
        foreach (var row in rows) row.PropertyChanged += Observe;
        try
        {
            foreach (var row in rows)
            {
                if (!OwnsRefresh()) return false;
                if (changed.Contains(row) || !Eligible(row)) continue;
                // Use the normal two-worker/16-pending route and ordinary
                // path checks. The existing root-refresh transfer can carry
                // only this pending disclosure, not a new automatic retry.
                StartExpandedLocalFolder(owner, row);
            }
            return OwnsRefresh();
        }
        finally
        {
            foreach (var row in rows) row.PropertyChanged -= Observe;
        }

        bool OwnsRefresh() => _fileTreeDirectoryRetirementEpoch == epoch &&
            OwnsPendingFolderRefreshSurface(owner, surface);

        bool Eligible(FileTreeNode row) => row.IsDirectory && row.IsExpanded &&
            row.HasDirectoryLoadError && !row.IsDirectoryLoading && !row.ChildrenLoaded &&
            row.Children.Count == 0 && IsVisibleDirectoryOwner(owner, row, surface);
    }

    private Dictionary<string, FolderReadAttempt> CapturePendingFolderRefresh(FileTreeReloadOwner owner)
    {
        Dictionary<string, FolderReadAttempt> pending = new(StringComparer.Ordinal);
        if (_fileTreeDirectoryLoadSurface is not { } surface || !OwnsPendingFolderRefreshSurface(owner, surface))
            return pending;
        foreach (var (key, slot) in _fileTreeDirectoryLoads)
            if (ReferenceEquals(key.Owner, owner) && slot.Desired is { } attempt &&
                !attempt.Token.IsCancellationRequested && attempt.Row.IsDirectoryLoading &&
                !attempt.Row.ChildrenLoaded && attempt.Row.Children.Count == 0 &&
                IsVisibleDirectoryOwner(owner, attempt.Row, surface) && ReferenceEquals(attempt.Surface, surface))
                pending.TryAdd(key.Relative, attempt);
        return pending;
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
        var pending = CapturePendingFolderRefresh(owner);
        // Retiring our own obsolete reads can publish IsDirectoryLoading
        // changes synchronously. A callback may leave Files/search and return
        // under the very same owner/surface. Any further full retirement
        // invalidates the captured intent even if all other identity matches.
        var transferEpoch = unchecked(_fileTreeDirectoryRetirementEpoch + 1);
        RetireFileTreeDirectoryLoads();
        if (!OwnsFileTreeReload(owner)) return;
        // A synchronous retirement observer may explicitly disclose a row
        // again. Preserve that newer exact read and row; request a current
        // listing rather than replace it with a snapshot preceding the click.
        if (!owner.Sequence.IsPending && _fileTreeDirectoryLoads.Any(pair =>
                ReferenceEquals(pair.Key.Owner, owner) && pair.Value.Desired is { } desired &&
                !desired.Token.IsCancellationRequested && IsVisibleDirectoryOwner(owner, desired.Row, desired.Surface)))
            RequestFileTreeReload(owner);
        if (owner.Sequence.IsPending ||
            TryApplyOwnedFileTreeDelta(owner, listings, ignoredNames, hasGitMarker, directoryReadsIdle))
        {
            // A delta (or a newer scan admitted by a callback) keeps the old
            // row objects. Restart only matching still-expanded visible rows.
            foreach (var attempt in pending.Values) RestartPending(attempt, attempt.Row);
            return;
        }

        var projectedPending = new List<(FolderReadAttempt Attempt, FileTreeNode Row)>();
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
        {
            // Mount unloaded projected rows collapsed. A collection subscriber
            // may retire the intent or explicitly change a row while publishing
            // it. Do not expose a pre-expanded ghost or replace the newer click.
            HashSet<FileTreeNode> changedDuringMount = new(ReferenceEqualityComparer.Instance);
            void ObserveMountedRow(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(FileTreeNode.IsExpanded) && sender is FileTreeNode row)
                    changedDuringMount.Add(row);
            }
            foreach (var (_, row) in projectedPending) row.PropertyChanged += ObserveMountedRow;
            try { RebuildVisibleFileTree(); }
            finally
            {
                foreach (var (_, row) in projectedPending) row.PropertyChanged -= ObserveMountedRow;
            }
            foreach (var (attempt, row) in projectedPending)
                if (!changedDuringMount.Contains(row)) RestartProjectedPending(attempt, row);
        }
        else
            RefreshOwnedFilenameSearch(owner);

        bool CanTransferPending(FolderReadAttempt attempt, FileTreeNode row) =>
            _fileTreeDirectoryRetirementEpoch == transferEpoch &&
            OwnsPendingFolderRefreshSurface(owner, attempt.Surface) &&
            VisibleFileTreeNodes.Contains(row) && row.IsDirectory && !row.ChildrenLoaded && row.Children.Count == 0 &&
            row.FullPath == attempt.FullPath && row.RelativePath == attempt.Relative;

        bool HasCurrentRead(FileTreeNode row) =>
            _fileTreeDirectoryLoads.TryGetValue((owner, row.RelativePath), out var slot) &&
            slot.Desired is { } desired && ReferenceEquals(desired.Row, row) && !desired.Token.IsCancellationRequested;

        void RestartProjectedPending(FolderReadAttempt attempt, FileTreeNode row)
        {
            if (!CanTransferPending(attempt, row) || row.IsExpanded || row.HasDirectoryLoadError || HasCurrentRead(row))
                return;
            row.IsExpanded = true;
            // Expansion itself can synchronously retire the scope or install a
            // newer explicit read. Only the still-current transfer may start.
            if (CanTransferPending(attempt, row) && !row.HasDirectoryLoadError &&
                IsVisibleDirectoryOwner(owner, row, attempt.Surface) && !HasCurrentRead(row))
                StartExpandedLocalFolder(owner, row);
            if (_fileTreeDirectoryRetirementEpoch != transferEpoch &&
                OwnsFileTreeReload(owner) && ReferenceEquals(_fileTreeDirectoryLoadSurface, attempt.Surface) &&
                VisibleFileTreeNodes.Contains(row) && row.IsExpanded && !row.ChildrenLoaded &&
                !row.IsDirectoryLoading && !row.HasDirectoryLoadError && !HasCurrentRead(row))
                row.IsExpanded = false;
        }

        void RestartPending(FolderReadAttempt attempt, FileTreeNode row)
        {
            // The refresh only carries disclosure intent, not the cancelled
            // worker's bytes or filesystem authority. StartExpandedLocalFolder
            // reuses the existing bounded slot and verifies the ordinary path
            // before and after its fresh directory enumeration.
            if (_fileTreeDirectoryRetirementEpoch == transferEpoch &&
                OwnsPendingFolderRefreshSurface(owner, attempt.Surface) &&
                IsVisibleDirectoryOwner(owner, row, attempt.Surface) &&
                row.IsDirectory && !row.ChildrenLoaded && row.Children.Count == 0 &&
                row.FullPath == attempt.FullPath && row.RelativePath == attempt.Relative)
                StartExpandedLocalFolder(owner, row);
        }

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
                else if (entry.IsDirectory && pending.TryGetValue(entry.RelativePath, out var attempt) &&
                    entry.FullPath == attempt.FullPath && entry.Name == attempt.Row.Name && depth == attempt.Row.Depth &&
                    _fileTreeDirectoryRetirementEpoch == transferEpoch &&
                    OwnsPendingFolderRefreshSurface(owner, attempt.Surface) &&
                    IsVisibleDirectoryOwner(owner, attempt.Row, attempt.Surface))
                {
                    // An exact current listing still names this unloaded
                    // directory. Carry its expanded intent to the new row;
                    // never transfer cached contents, old tasks or errors.
                    projectedPending.Add((attempt, node));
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
