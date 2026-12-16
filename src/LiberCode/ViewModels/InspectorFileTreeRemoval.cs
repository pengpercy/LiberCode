using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class VisibleFileTreeCollection : ObservableCollection<FileTreeNode>
    {
        public void RemoveSubtree(int index, int length)
        {
            CheckReentrancy();
            var removed = new List<FileTreeNode>(length);
            for (var i = 0; i < length; i++) removed.Add(Items[index + i]);
            if (Items is List<FileTreeNode> rows)
                rows.RemoveRange(index, length);
            else
                for (var i = index + length - 1; i >= index; i--) Items.RemoveAt(i);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, removed, index));
        }
    }

    private bool TryApplySingleFileTreeRemoval(FileTreeReloadOwner owner,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> listings, HashSet<string> ignoredNames, bool hasGitMarker)
    {
        if (!OwnsFileTreeReload(owner) || !owner.HasSnapshot || !IsRightPanelOpen || !IsFilesTab ||
            !IsFileTreeVisible || !string.IsNullOrWhiteSpace(FileTreeSearchQuery) || _fileMentionDrag is not null ||
            hasGitMarker != (_fileTreeDecorationLifetime is not null) || !_gitignoreNames.SetEquals(ignoredNames) ||
            listings.Count > LocalFileTreeRemovalPlan.MaxDirectories) return false;
        var prior = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(StringComparer.Ordinal);
        var folders = new Dictionary<string, (string Full, List<FileTreeNode> Nodes)>(StringComparer.Ordinal);
        var pending = new Queue<(string Relative, string Full, List<FileTreeNode> Nodes)>();
        pending.Enqueue(("", owner.Root, _fileTreeRoots));
        var total = 0;
        while (pending.TryDequeue(out var folder))
        {
            if (prior.Count >= LocalFileTreeRemovalPlan.MaxDirectories ||
                folder.Nodes.Count > LocalFileTreeRemovalPlan.MaxEntries - total ||
                !folders.TryAdd(folder.Relative, (folder.Full, folder.Nodes))) return false;
            total += folder.Nodes.Count;
            prior.Add(folder.Relative, folder.Nodes.Select(node =>
                new LocalFileTreeEntry(node.Name, node.FullPath, node.RelativePath, node.IsDirectory)).ToArray());
            foreach (var node in folder.Nodes)
                if (node.IsDirectory && node.ChildrenLoaded)
                    pending.Enqueue((node.RelativePath, node.FullPath, node.Children));
        }

        if (LocalFileTreeRemovalPlan.TryCreate(prior, listings) is not { } plan ||
            !folders.TryGetValue(plan.ParentRelativePath, out var parent) ||
            parent.Nodes[plan.ChildIndex] is not { IsDirectory: true } target ||
            target.RelativePath != plan.SubtreeRelativePath) return false;

        // Validate the flattened view before a single collection event. No
        // inferred edits to a stale search, expansion or recycled presentation.
        var visible = new List<FileTreeNode>();
        AddVisible(_fileTreeRoots);
        if (!visible.SequenceEqual(VisibleFileTreeNodes)) return false;
        var first = visible.IndexOf(target);
        var length = 0;
        if (first >= 0)
        {
            length = 1;
            while (first + length < visible.Count && visible[first + length].Depth > target.Depth) length++;
        }

        CancelFileTreeDecoration();
        if (hasGitMarker)
            _fileTreeDecorationLifetime = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        parent.Nodes.RemoveAt(plan.ChildIndex);
        if (first >= 0)
        {
            if (_selectedFileTreeNode is { } selected && visible.GetRange(first, length).Contains(selected))
                SelectFileTreeNode(null);
            _visibleFileTreeNodes.RemoveSubtree(first, length);
        }
        ResetVisibleContents();
        foreach (var key in listings.Keys)
        {
            var retained = folders[key];
            RequestFileTreeDecoration(owner.Root, retained.Full, retained.Nodes);
        }
        return true;

        void AddVisible(List<FileTreeNode> siblings)
        {
            foreach (var node in siblings)
            {
                visible.Add(node);
                if (node.IsDirectory && node.IsExpanded) AddVisible(node.Children);
            }
        }
    }
}
