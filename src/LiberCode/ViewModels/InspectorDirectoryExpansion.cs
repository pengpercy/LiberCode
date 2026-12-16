using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool TryReadExpandedLocalFolder(FileTreeReloadOwner owner, FileTreeNode node)
    {
        if (!OwnsFileTreeReload(owner) || !node.IsExpanded) return false;
        try
        {
            if (!IsOrdinaryTreeFolder(owner, node)) return false;
            // This existing reader throws instead of returning a partial list.
            // A genuinely empty, complete enumeration remains a cache hit.
            var entries = LocalFileTreeListing.ReadDirectory(owner.Root, node.FullPath, owner.Token);
            if (!OwnsFileTreeReload(owner) || !node.IsExpanded || !IsOrdinaryTreeFolder(owner, node)) return false;
            var children = entries.Select(entry => CreateUnfilteredFileTreeNode(entry.Name, entry.FullPath,
                entry.RelativePath, entry.IsDirectory, node.Depth + 1)).ToList();
            node.Children.Clear();
            node.Children.AddRange(children);
            node.ChildrenLoaded = true;
            RequestFileTreeDecoration(owner.Root, node.FullPath, children);
            return true;
        }
        catch (OperationCanceledException) when (owner.Token.IsCancellationRequested) { return false; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool IsOrdinaryTreeFolder(FileTreeReloadOwner owner, FileTreeNode node)
    {
        if (node.RelativePath.Length is 0 or > 4096 || !ProjectWorkspace.ContainsFolder(owner.Root, node.FullPath) ||
            !ProjectWorkspace.PathComparer.Equals(Path.GetRelativePath(owner.Root, node.FullPath), node.RelativePath))
            return false;
        // Walk only the known checkout-relative parents. This is ordinary
        // tree metadata, not an increased file-content authorization.
        var path = owner.Root;
        foreach (var component in node.RelativePath.Split(Path.DirectorySeparatorChar))
        {
            if (component is "" or "." or ".." || component.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                component.Any(char.IsControl)) return false;
            path = Path.Combine(path, component);
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) !=
                FileAttributes.Directory) return false;
        }
        return ProjectWorkspace.PathComparer.Equals(path, node.FullPath);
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
