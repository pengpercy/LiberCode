using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // The palette receives names, never file paths or mutable tree nodes.
    internal sealed class PaletteFileRow(string label, string relativePath)
    {
        internal string Label { get; } = label;
        internal string RelativePath { get; } = relativePath;
    }

    internal sealed class PaletteFileSession(IReadOnlyList<PaletteFileRow> rows)
    {
        internal IReadOnlyList<PaletteFileRow> Rows { get; } = rows;
    }

    private const int MaximumPaletteFileNodes = 4096;
    private const int MaximumPaletteFileDepth = 32;

    private sealed record PaletteFileMember(FileTreeNode Node, FileTreeNode[] Parents);

    private sealed record PaletteFileLease(PaletteFileSession Session, long Generation, FileTreeReloadOwner Tree,
        ProjectOption Project, string Context, int Navigation, Dictionary<PaletteFileRow, PaletteFileMember> Members)
    {
        internal bool Consumed;
    }

    private long _paletteFilesGeneration;
    private PaletteFileLease? _paletteFilesLease;

    // UI thread only. Observe the committed Files snapshot, never start or wait
    // for a tree load. A cold/over-budget tree must not masquerade as a complete list.
    internal PaletteFileSession? CapturePaletteFiles()
    {
        _paletteFilesLease = null;
        var generation = ++_paletteFilesGeneration;
        if (_fileTreeReload is not { HasSnapshot: true } tree || !OwnsFileTreeReload(tree) ||
            tree.Sequence.IsPending || IsFileTreeRefreshOverBudget || IsImportedPreview ||
            _hostLifetime.IsCancellationRequested ||
            CurrentProject is not { IsRemote: false, IsArchived: false } project ||
            ComposerContextId is not { } context || !Path.IsPathFullyQualified(tree.Root))
            return null;

        List<PaletteFileRow> rows = [];
        var members = new Dictionary<PaletteFileRow, PaletteFileMember>(ReferenceEqualityComparer.Instance);
        List<FileTreeNode> parents = [];
        var remaining = MaximumPaletteFileNodes;
        if (!Capture(_fileTreeRoots, tree.Root) || generation != _paletteFilesGeneration) return null;
        var session = new PaletteFileSession(Array.AsReadOnly(rows.ToArray()));
        _paletteFilesLease = new(session, generation, tree, project, context, _inspectorOpenFileRequest, members);
        return session;

        bool Capture(IReadOnlyList<FileTreeNode> nodes, string parent)
        {
            if (parents.Count > MaximumPaletteFileDepth || nodes.Count > remaining) return false;
            remaining -= nodes.Count;
            foreach (var node in nodes)
            {
                if (node.IsNameSearchResult || node.FullPath.Length is 0 or > 4096 ||
                    node.RelativePath.Length is 0 or > 4096 || !Path.IsPathFullyQualified(node.FullPath) ||
                    WorkspaceFilePreviewRoute.Resolve(node.FullPath, tree.Root, [tree.Root])
                        is not { Kind: WorkspaceFilePreviewKind.File, Path: { } path } ||
                    !ProjectWorkspace.PathComparer.Equals(path, node.FullPath) ||
                    !ProjectWorkspace.PathComparer.Equals(Path.GetDirectoryName(path), parent) ||
                    !ProjectWorkspace.PathComparer.Equals(Path.GetRelativePath(tree.Root, path), node.RelativePath))
                    continue;
                if (node.IsDirectory)
                {
                    if (node is not { ChildrenLoaded: true, IsDirectoryLoading: false, HasDirectoryLoadError: false })
                        continue;
                    parents.Add(node);
                    if (!Capture(node.Children, path)) return false;
                    parents.RemoveAt(parents.Count - 1);
                    continue;
                }

                var row = new PaletteFileRow(node.Name, node.RelativePath.Replace(Path.DirectorySeparatorChar, '/'));
                rows.Add(row);
                members.Add(row, new(node, parents.ToArray()));
            }
            return true;
        }
    }

    internal void RetirePaletteFiles(PaletteFileSession session)
    {
        if (!ReferenceEquals(_paletteFilesLease?.Session, session)) return;
        InvalidatePaletteFiles();
    }

    internal void InvalidatePaletteFiles()
    {
        _paletteFilesLease = null;
        _paletteFilesGeneration++;
    }

    private bool OwnsPaletteFile(PaletteFileLease lease, PaletteFileMember member)
    {
        if (!ReferenceEquals(_paletteFilesLease, lease) || lease.Generation != _paletteFilesGeneration ||
            !OwnsFileTreeReload(lease.Tree) || !lease.Tree.HasSnapshot || lease.Tree.Sequence.IsPending ||
            IsFileTreeRefreshOverBudget || IsImportedPreview || _hostLifetime.IsCancellationRequested ||
            IsOverlayOpen || IsSettingsOpen || IsModelPickerOpen ||
            ComposerContextId != lease.Context || !ReferenceEquals(CurrentProject, lease.Project) ||
            lease.Project.IsArchived)
            return false;

        IReadOnlyList<FileTreeNode> nodes = _fileTreeRoots;
        foreach (var parent in member.Parents)
        {
            if (parent is not { ChildrenLoaded: true, IsDirectoryLoading: false, HasDirectoryLoadError: false } ||
                !nodes.Any(node => ReferenceEquals(node, parent))) return false;
            nodes = parent.Children;
        }
        return nodes.Any(node => ReferenceEquals(node, member.Node));
    }

    internal bool CanOpenPaletteFile(PaletteFileSession session, PaletteFileRow row) =>
        _paletteFilesLease is { Consumed: false } lease && ReferenceEquals(lease.Session, session) &&
        lease.Navigation == _inspectorOpenFileRequest && lease.Members.TryGetValue(row, out var member) &&
        OwnsPaletteFile(lease, member);

    internal async Task OpenPaletteFileAsync(PaletteFileSession session, PaletteFileRow row)
    {
        if (!CanOpenPaletteFile(session, row) || _paletteFilesLease is not { } lease ||
            !lease.Members.TryGetValue(row, out var member)) return;
        lease.Consumed = true;
        var path = member.Node.FullPath;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token, lease.Tree.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(path, lease.Tree.Root, [lease.Tree.Root],
                    deadline.Token) is null || deadline.IsCancellationRequested ||
                lease.Navigation != _inspectorOpenFileRequest || !OwnsPaletteFile(lease, member)) return;
            // Preserve the normal owned editor flush and preview checks. Filename
            // metadata does not grant a new root or execute an external opener.
            var file = new InlineFileReference(member.Node.Name, path, null, "",
                Path.GetExtension(path).TrimStart('.').ToUpperInvariant());
            await OpenFileInRightPanelCoreAsync(file, () => OwnsPaletteFile(lease, member));
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // An unavailable path or retired owner has no file navigation.
        }
        finally { RetirePaletteFiles(session); }
    }
}
