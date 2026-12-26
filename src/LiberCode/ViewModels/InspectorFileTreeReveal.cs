using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record InspectorFileReveal(InlineFileReference File, ProjectOption Project, string Context, long Visit,
        string Root, string Path, string Relative, int Navigation, long ViewEpoch);

    internal sealed record InspectorFileRevealResult(InspectorFileReveal Owner, FileTreeNode Row,
        long Request, int Navigation, long ViewEpoch);

    private long _fileTreeRevealRequest;
    private long _fileTreeRevealViewEpoch;

    internal InspectorFileReveal? CaptureInspectorFileReveal()
    {
        if (!IsRightPanelOpen || !IsFilesTab || !IsFileViewerVisible || IsInspectorTextEditing || IsStaticPreview ||
            IsOrchestrationClosing || _hostLifetime.IsCancellationRequested || ActiveInspectorFile is not { } file ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project || ComposerContextId is not { } context)
            return null;

        var root = InspectorWorkingDirectory;
        if (WorkspaceFilePreviewRoute.Resolve(file.FullPath, root, [root]) is not
            { Kind: WorkspaceFilePreviewKind.File, Path: { } full }) return null;
        var relative = Path.GetRelativePath(root, full).Replace(Path.DirectorySeparatorChar, '/');
        // The helper intentionally returns empty for both root-level files and
        // invalid input. A nested path must prove its complete parent chain.
        var segments = relative.Count(ch => ch == '/');
        if (relative is "." or ".." or ".git" || relative.Contains('\\') ||
            relative.Contains(':') || relative.Length is 0 or > 4096 || relative.Any(char.IsControl) ||
            WorkspaceFileTreeReveal.AncestorDirectories(relative).Count != segments) return null;
        return new(file, project, context, ComposerDraftVisit, root, full, relative,
            _inspectorOpenFileRequest, _fileTreeRevealViewEpoch);
    }

    internal async Task<InspectorFileRevealResult?> RevealInspectorFileInTreeAsync(InspectorFileReveal owner, Func<bool> ownsView)
    {
        var request = ++_fileTreeRevealRequest;
        bool Current() => request == _fileTreeRevealRequest && ownsView() &&
            CaptureInspectorFileReveal() is { } current && ReferenceEquals(current.File, owner.File) &&
            ReferenceEquals(current.Project, owner.Project) && current.Context == owner.Context &&
            current.Visit == owner.Visit && current.Navigation == owner.Navigation && current.ViewEpoch == owner.ViewEpoch &&
            ProjectWorkspace.PathComparer.Equals(current.Root, owner.Root) &&
            ProjectWorkspace.PathComparer.Equals(current.Path, owner.Path);
        if (!Current()) return null;

        EnsureFileTreeLoaded();
        if (_fileTreeReload is not { } tree || !OwnsFileTreeReload(tree)) return null;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token, tree.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var ancestors = WorkspaceFileTreeReveal.AncestorDirectories(owner.Relative);
        var paths = ancestors.Select(path => path.Replace('/', Path.DirectorySeparatorChar)).ToHashSet(StringComparer.Ordinal);
        if (CaptureFailedFileTreeFolders().Keys.Any(paths.Contains)) return null;
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> listings;
        try
        {
            var identity = await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(owner.Path, owner.Root, [owner.Root], token);
            if (identity is null || !Current()) return null;
            listings = await Task.Run(() => LocalFileTreeListing.Read(owner.Root, paths, token), token);
            if (identity != await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(owner.Path, owner.Root, [owner.Root], token))
                return null;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception) { return null; }
        if (token.IsCancellationRequested || !Current() || !OwnsFileTreeReload(tree)) return null;

        // Resolve the entire chain before changing any expansion or search state.
        // Keep existing row identities and unrelated folders/tabs as-is.
        if (!listings.TryGetValue("", out var roots)) return null;
        var newRoots = tree.HasSnapshot ? null : roots.Select(entry => CreateUnfilteredFileTreeNode(
            entry.Name, entry.FullPath, entry.RelativePath, entry.IsDirectory, 0)).ToList();
        IReadOnlyList<FileTreeNode> siblings = newRoots ?? _fileTreeRoots;
        var chain = new List<(FileTreeNode Folder, List<FileTreeNode>? NewChildren)>();
        foreach (var logical in ancestors)
        {
            var relative = logical.Replace('/', Path.DirectorySeparatorChar);
            var folder = siblings.FirstOrDefault(node => node.IsDirectory &&
                ProjectWorkspace.PathComparer.Equals(node.RelativePath, relative));
            if (folder is null || folder.HasDirectoryLoadError || !listings.TryGetValue(relative, out var entries)) return null;
            var children = folder.ChildrenLoaded ? null : entries.Select(entry => CreateUnfilteredFileTreeNode(
                entry.Name, entry.FullPath, entry.RelativePath, entry.IsDirectory, folder.Depth + 1)).ToList();
            chain.Add((folder, children));
            siblings = children ?? folder.Children;
        }
        var target = siblings.FirstOrDefault(node => !node.IsDirectory &&
            ProjectWorkspace.PathComparer.Equals(node.FullPath, owner.Path));
        if (target is null || !Current() || !OwnsFileTreeReload(tree) || _fileTreeRangeDeferred is not null) return null;
        // A successful reveal is itself navigation. Fence competing file opens
        // before publishing, then bind the scroll to the new tree-mode epoch.
        var navigation = ++_inspectorOpenFileRequest;

        if (newRoots is not null)
        {
            _fileTreeRoots.Clear();
            _fileTreeRoots.AddRange(newRoots);
            tree.HasSnapshot = true;
            RequestFileTreeDecoration(owner.Root, owner.Root, newRoots);
        }
        foreach (var (folder, children) in chain)
        {
            if (children is not null)
            {
                folder.Children.Clear();
                folder.Children.AddRange(children);
                folder.ChildrenLoaded = true;
                RequestFileTreeDecoration(owner.Root, folder.FullPath, children);
            }
            folder.IsExpanded = true;
        }
        if (chain.Any(item => item.NewChildren is not null) && tree.Sequence.IsPending)
            RequestFileTreeReload(tree);
        if (!string.IsNullOrWhiteSpace(FileTreeSearchQuery)) FileTreeSearchQuery = "";
        else RebuildVisibleFileTree();
        SelectFileTreeNode(target);
        IsViewingInspectorFile = false;
        return new(owner, target, request, navigation, _fileTreeRevealViewEpoch);
    }

    internal bool OwnsInspectorFileRevealResult(InspectorFileRevealResult result) =>
        result.Request == _fileTreeRevealRequest && result.Navigation == _inspectorOpenFileRequest &&
        result.ViewEpoch == _fileTreeRevealViewEpoch && IsRightPanelOpen && IsFilesTab && !IsViewingInspectorFile &&
        ReferenceEquals(ActiveInspectorFile, result.Owner.File) && ReferenceEquals(CurrentProject, result.Owner.Project) &&
        ComposerContextId == result.Owner.Context && ComposerDraftVisit == result.Owner.Visit &&
        ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, result.Owner.Root) &&
        result.Row.IsSelected && VisibleFileTreeNodes.Contains(result.Row);
}
