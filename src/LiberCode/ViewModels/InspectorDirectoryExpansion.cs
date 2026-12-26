using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // Limit actual directory enumeration across all native windows. A retired
    // worker keeps its slot until the filesystem operation physically exits.
    private static readonly SemaphoreSlim FileTreeDirectoryReadSlots = new(2, 2);
    private const int MaximumPendingFolderRows = 16;
    private readonly Dictionary<(FileTreeReloadOwner Owner, string Relative), FolderReadSlot> _fileTreeDirectoryLoads = [];
    private object? _fileTreeDirectoryLoadSurface;
    // Full retirement withdraws the surface's current disclosure intent.
    // Capture/refresh must distinguish a leave-and-return of the same surface.
    private long _fileTreeDirectoryRetirementEpoch;

    private sealed record FolderReadAttempt(object Surface, FileTreeNode Row, string FullPath, string Relative,
        CancellationTokenSource Lifetime, CancellationToken Token);

    private sealed class FolderReadSlot
    {
        internal FolderReadAttempt? Active;
        internal FolderReadAttempt? Desired;
    }

    internal void SetFileTreeDirectoryLoadSurface(object owner, bool attached)
    {
        if (attached ? ReferenceEquals(_fileTreeDirectoryLoadSurface, owner) :
            !ReferenceEquals(_fileTreeDirectoryLoadSurface, owner)) return;
        _fileTreeDirectoryLoadSurface = attached ? owner : null;
        RetireFileTreeDirectoryLoads();
    }

    private bool IsVisibleDirectoryOwner(FileTreeReloadOwner owner, FileTreeNode row, object surface) =>
        ReferenceEquals(_fileTreeDirectoryLoadSurface, surface) &&
        OwnsFileTreeReload(owner) && IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && row.IsExpanded &&
        !IsFileContentSearchMode && string.IsNullOrWhiteSpace(FileTreeSearchQuery) && VisibleFileTreeNodes.Contains(row);

    private void StartExpandedLocalFolder(FileTreeReloadOwner owner, FileTreeNode row)
    {
        if (_fileTreeDirectoryLoadSurface is not { } surface ||
            !IsVisibleDirectoryOwner(owner, row, surface) || row.ChildrenLoaded) return;
        var key = (owner, row.RelativePath);
        if (!_fileTreeDirectoryLoads.TryGetValue(key, out var slot))
        {
            if (_fileTreeDirectoryLoads.Count >= MaximumPendingFolderRows)
            {
                row.HasDirectoryLoadError = true;
                return;
            }
            _fileTreeDirectoryLoads.Add(key, slot = new());
        }
        if (slot.Desired is { } desired && ReferenceEquals(desired.Row, row)) return;
        RetireFolderRead(slot);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
        slot.Desired = new(surface, row, row.FullPath, row.RelativePath, lifetime, lifetime.Token);
        row.IsDirectoryLoading = true;
        StartDesiredFolderRead(key, slot);
    }

    private void StartDesiredFolderRead((FileTreeReloadOwner Owner, string Relative) key, FolderReadSlot slot)
    {
        if (slot.Active is not null || slot.Desired is not { } attempt) return;
        slot.Active = attempt;
        _ = ReadExpandedFolderAsync(key, slot, attempt);
    }

    private void RetireFolderRead(FolderReadSlot slot)
    {
        if (slot.Desired is not { } pending) return;
        slot.Desired = null;
        pending.Row.IsDirectoryLoading = false;
        pending.Lifetime.Cancel();
        if (!ReferenceEquals(slot.Active, pending)) pending.Lifetime.Dispose();
    }

    private void RetireFileTreeDirectoryLoads(bool collapseRetiredDisclosures = false)
    {
        unchecked { _fileTreeDirectoryRetirementEpoch++; }
        // IsDirectoryLoading notifications may synchronously run another
        // disclosure. Retire only the attempts owned at this boundary, not
        // a newly installed desired read in a previously captured slot.
        var retired = _fileTreeDirectoryLoads.Select(pair =>
            (Key: pair.Key, Slot: pair.Value, Attempt: pair.Value.Desired)).ToArray();
        foreach (var (key, slot, attempt) in retired)
        {
            if (attempt is null || !ReferenceEquals(slot.Desired, attempt)) continue;
            RetireFolderRead(slot);
            // Contents can return to the original tree without a root reload.
            // An unloaded retired disclosure must not appear expanded without
            // its worker. Preserve any newer explicit read or loaded/error row.
            var row = attempt.Row;
            if (collapseRetiredDisclosures && OwnsFileTreeReload(key.Owner) &&
                ReferenceEquals(_fileTreeDirectoryLoadSurface, attempt.Surface) &&
                VisibleFileTreeNodes.Contains(row) && row.IsExpanded && !row.ChildrenLoaded &&
                row.Children.Count == 0 && !row.IsDirectoryLoading && !row.HasDirectoryLoadError &&
                (!_fileTreeDirectoryLoads.TryGetValue(key, out var current) ||
                    current.Desired is null))
                row.IsExpanded = false;
        }
    }

    private void RetireInvisibleFileTreeDirectoryLoads()
    {
        foreach (var (key, slot) in _fileTreeDirectoryLoads.ToArray())
            if (slot.Desired is { } pending && !IsVisibleDirectoryOwner(key.Owner, pending.Row, pending.Surface))
                RetireFolderRead(slot);
    }

    private async Task ReadExpandedFolderAsync((FileTreeReloadOwner Owner, string Relative) key, FolderReadSlot slot,
        FolderReadAttempt attempt)
    {
        IReadOnlyList<LocalFileTreeEntry>? entries = null;
        try
        {
            await FileTreeDirectoryReadSlots.WaitAsync(attempt.Token);
            try
            {
                entries = await Task.Run(() =>
                {
                    attempt.Token.ThrowIfCancellationRequested();
                    if (!IsOrdinaryTreeFolder(key.Owner.Root, attempt.FullPath, attempt.Relative)) return null;
                    var result = LocalFileTreeListing.ReadDirectory(key.Owner.Root, attempt.FullPath, attempt.Token,
                        LocalFileTreeListing.MaximumDirectoryEntries);
                    return IsOrdinaryTreeFolder(key.Owner.Root, attempt.FullPath, attempt.Relative) ? result : null;
                }, attempt.Token);
            }
            finally { FileTreeDirectoryReadSlots.Release(); }
        }
        catch (OperationCanceledException) when (attempt.Token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception) { }

        try
        {
            if (!ReferenceEquals(slot.Desired, attempt)) return;
            slot.Desired = null;
            var row = attempt.Row;
            if (!attempt.Token.IsCancellationRequested && IsVisibleDirectoryOwner(key.Owner, row, attempt.Surface) &&
                !row.ChildrenLoaded)
            {
                if (entries is null) row.HasDirectoryLoadError = true;
                else
                {
                    var children = entries.Select(entry => CreateUnfilteredFileTreeNode(entry.Name,
                        entry.FullPath, entry.RelativePath, entry.IsDirectory, row.Depth + 1)).ToList();
                    row.Children.Clear();
                    row.Children.AddRange(children);
                    row.ChildrenLoaded = true;
                    row.HasDirectoryLoadError = false;
                    RequestFileTreeDecoration(key.Owner.Root, row.FullPath, children);
                    if (key.Owner.Sequence.IsPending) RequestFileTreeReload(key.Owner);
                    RebuildVisibleFileTree();
                }
            }
            row.IsDirectoryLoading = false;
        }
        finally
        {
            slot.Active = null;
            attempt.Lifetime.Dispose();
            // Only a new explicit expansion can add another desired attempt;
            // stale completion neither republishes nor clears that attempt.
            if (slot.Desired is { } next && !IsVisibleDirectoryOwner(key.Owner, next.Row, next.Surface))
                RetireFolderRead(slot);
            if (slot.Desired is null) _fileTreeDirectoryLoads.Remove(key);
            else StartDesiredFolderRead(key, slot);
        }
    }

    private static bool IsOrdinaryTreeFolder(string root, string fullPath, string relative)
    {
        if (relative.Length is 0 or > 4096 || !ProjectWorkspace.ContainsFolder(root, fullPath) ||
            !ProjectWorkspace.PathComparer.Equals(Path.GetRelativePath(root, fullPath), relative))
            return false;
        // Walk only the known checkout-relative parents. This is ordinary
        // tree metadata, not an increased file-content authorization.
        var path = root;
        foreach (var component in relative.Split(Path.DirectorySeparatorChar))
        {
            if (component is "" or "." or ".." || component.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                component.Any(char.IsControl)) return false;
            path = Path.Combine(path, component);
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) !=
                FileAttributes.Directory) return false;
        }
        return ProjectWorkspace.PathComparer.Equals(path, fullPath);
    }

    private Dictionary<string, bool> CaptureFailedFileTreeFolders()
    {
        var failures = new Dictionary<string, bool>(StringComparer.Ordinal);
        Remember(_fileTreeRoots);
        return failures;

        void Remember(IReadOnlyList<FileTreeNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (!node.IsDirectory) continue;
                if (node.HasDirectoryLoadError) failures.TryAdd(node.RelativePath, node.IsExpanded);
                if (node.ChildrenLoaded) Remember(node.Children);
            }
        }
    }
}
