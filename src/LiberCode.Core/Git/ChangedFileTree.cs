using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

/// <summary>A pre-order display row. Only leaves carry the source identity; paths are never lookup keys.</summary>
public sealed record ChangedFileNode<T>(string Name, string Path, int Depth, long Added, long Removed, T? File)
    where T : class
{
    public bool LineCountsUnavailable { get; init; }
}

public static class ChangedFileTree
{
    public static IReadOnlyList<ChangedFileNode<T>> Build<T>(
        IEnumerable<(string Path, int Added, int Removed, T File)> files) where T : class =>
        Build(files, null);

    public static IReadOnlyList<ChangedFileNode<T>> Build<T>(
        IEnumerable<(string Path, int Added, int Removed, T File)> files, Func<T, bool>? countsUnavailable) where T : class
    {
        var root = new Node<T>("");
        foreach (var (path, added, removed, file) in files)
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var parent = root;
            var unread = countsUnavailable?.Invoke(file) == true;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (!parent.Folders.TryGetValue(parts[i], out var folder))
                    parent.Folders.Add(parts[i], folder = new(parts[i]));
                folder.LineCountsUnavailable |= unread;
                folder.Added += added;
                folder.Removed += removed;
                parent = folder;
            }
            // Keep duplicates and case variants distinct, even under identical display captions.
            parent.Leaves.Add(new(parts[^1], file) { Added = added, Removed = removed, LineCountsUnavailable = unread });
        }

        var result = new List<ChangedFileNode<T>>();
        var pending = new Stack<(Node<T> Node, string Parent, int Depth)>();
        PushChildren(root, "", 0);
        while (pending.TryPop(out var item))
        {
            var node = item.Node;
            var name = node.Name;
            if (node.Folders.Count == 1 && node.Leaves.Count == 0)
            {
                var parts = new List<string> { name };
                while (node.Folders.Count == 1 && node.Leaves.Count == 0)
                {
                    node = node.Folders.Values.First();
                    parts.Add(node.Name);
                }
                name = string.Join('/', parts);
            }
            var path = item.Parent.Length == 0 ? name : item.Parent + "/" + name;
            result.Add(new(name, path, item.Depth, node.Added, node.Removed, node.File)
                { LineCountsUnavailable = node.LineCountsUnavailable });
            if (node.File is null) PushChildren(node, path, item.Depth + 1);
        }
        return result;

        void PushChildren(Node<T> parent, string path, int depth)
        {
            foreach (var child in parent.Folders.Values.Concat(parent.Leaves)
                .OrderBy(child => child, Node<T>.Order).Reverse())
                pending.Push((child, path, depth));
        }
    }

    private sealed class Node<T>(string name, T? file = null) where T : class
    {
        internal static readonly IComparer<Node<T>> Order = Comparer<Node<T>>.Create((a, b) =>
            FileTreeDisplayOrder.Compare(a.Name, a.File is null, b.Name, b.File is null));
        internal readonly string Name = name;
        internal readonly T? File = file;
        internal long Added, Removed;
        internal bool LineCountsUnavailable;
        internal readonly Dictionary<string, Node<T>> Folders = new(StringComparer.Ordinal);
        internal readonly List<Node<T>> Leaves = [];
    }
}
