using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record InspectorSiblingFiles(InspectorFileReveal Scope, IReadOnlyList<FileTreeNode> Rows);

    internal InspectorSiblingFiles? CaptureInspectorSiblingFiles()
    {
        if (CaptureInspectorFileReveal() is not { } scope || _fileTreeReload is not { HasSnapshot: true } tree ||
            !OwnsFileTreeReload(tree) || tree.Sequence.IsPending || IsFileTreeRefreshOverBudget) return null;

        IReadOnlyList<FileTreeNode> rows = _fileTreeRoots;
        foreach (var ancestor in WorkspaceFileTreeReveal.AncestorDirectories(scope.Relative))
        {
            var relative = ancestor.Replace('/', Path.DirectorySeparatorChar);
            var folder = rows.FirstOrDefault(node => node.IsDirectory &&
                ProjectWorkspace.PathComparer.Equals(node.RelativePath, relative));
            if (folder is not { ChildrenLoaded: true, HasDirectoryLoadError: false, IsDirectoryLoading: false }) return null;
            rows = folder.Children;
        }
        if (!rows.Any(row => !row.IsDirectory && ProjectWorkspace.PathComparer.Equals(row.FullPath, scope.Path)))
            return null;
        var parent = Path.GetDirectoryName(scope.Path)!;
        var children = PickLoadedSiblingRows(rows, parent);
        return children.Length == 0 ? null : new(scope, children);
    }

    internal FileTreeNode[] InspectorSiblingSubfolder(InspectorSiblingFiles offer, FileTreeNode folder)
    {
        if (!OwnsInspectorSiblingFiles(offer) || !offer.Rows.Any(row => ReferenceEquals(row, folder)) ||
            folder is not { IsDirectory: true, ChildrenLoaded: true, HasDirectoryLoadError: false, IsDirectoryLoading: false })
            return [];
        return PickLoadedSiblingRows(folder.Children, folder.FullPath);
    }

    private static FileTreeNode[] PickLoadedSiblingRows(IReadOnlyList<FileTreeNode> rows, string parent)
    {
        // This affordance is only a small projection of the existing snapshot
        // and must not cause another listing or quietly present a partial one.
        if (rows.Count is 0 or > 64) return [];
        return rows.Where(row => !row.IsNameSearchResult &&
                ProjectWorkspace.PathComparer.Equals(Path.GetDirectoryName(row.FullPath), parent))
            .OrderBy(row => row, Comparer<FileTreeNode>.Create((left, right) =>
                FileTreeDisplayOrder.Compare(left.Name, left.IsDirectory, right.Name, right.IsDirectory)))
            .ToArray();
    }

    internal bool OwnsInspectorSiblingFiles(InspectorSiblingFiles offer)
    {
        if (CaptureInspectorSiblingFiles() is not { } current) return false;
        var before = offer.Scope;
        var after = current.Scope;
        return ReferenceEquals(before.File, after.File) && ReferenceEquals(before.Project, after.Project) &&
            before.Context == after.Context && before.Visit == after.Visit && before.Navigation == after.Navigation &&
            before.ViewEpoch == after.ViewEpoch && ProjectWorkspace.PathComparer.Equals(before.Root, after.Root) &&
            offer.Rows.Count == current.Rows.Count &&
            offer.Rows.Zip(current.Rows).All(pair => ReferenceEquals(pair.First, pair.Second));
    }

    internal async Task OpenInspectorSiblingFileAsync(InspectorSiblingFiles offer, FileTreeNode row, FileTreeNode? parent,
        Func<bool> viewOwns)
    {
        bool Current()
        {
            if (row.IsDirectory || !viewOwns() || !OwnsInspectorSiblingFiles(offer)) return false;
            var expected = parent is null ? offer.Rows : InspectorSiblingSubfolder(offer, parent);
            return expected.Any(candidate => ReferenceEquals(candidate, row));
        }
        if (!Current()) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            if (await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(row.FullPath, offer.Scope.Root,
                    [offer.Scope.Root], deadline.Token) is null || deadline.IsCancellationRequested || !Current()) return;
            // Use the existing local preview path/permission boundary. A menu
            // row grants no extra roots, string target or editor launch.
            await OpenFileInRightPanelAsync(CreateFileReference(row.FullPath));
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // Ordinary stale/unavailable paths or closed owners do not navigate.
        }
    }
}
