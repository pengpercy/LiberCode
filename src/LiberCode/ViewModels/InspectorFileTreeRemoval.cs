using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed class VisibleFileTreeCollection : ObservableCollection<FileTreeNode>
    {
        public void InsertSubtree(int index, FileTreeNode[] nodes)
        {
            CheckReentrancy();
            if (Items is List<FileTreeNode> rows)
                rows.InsertRange(index, nodes);
            else
                for (var i = 0; i < nodes.Length; i++) Items.Insert(index + i, nodes[i]);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, nodes, index));
        }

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

    private bool TryToggleCachedFileTreeFolder(FileTreeNode folder)
    {
        if (_fileTreeReload is not { HasSnapshot: true } owner ||
            _fileTreeDirectoryLoadSurface is not { } surface) return false;
        if (!OwnsToggle() || !folder.ChildrenLoaded || folder.IsDirectoryLoading || folder.HasDirectoryLoadError)
            return false;

        var index = VisibleFileTreeNodes.IndexOf(folder);
        var expand = !folder.IsExpanded;
        var descendants = new List<FileTreeNode>();
        var unique = new HashSet<FileTreeNode>(ReferenceEqualityComparer.Instance);
        if (index < 0 || !Collect(folder) || !MatchesProjection()) return false;

        // Keep the selected folder and all unrelated visible rows mounted.
        // Do not apply offsets to a new projection if a notification changes the owner.
        folder.IsExpanded = expand;
        if (!OwnsToggle() || folder.IsExpanded != expand) return true;
        var verified = 0;
        if (!MatchesCachedChildren(folder, ref verified) || verified != descendants.Count || !MatchesProjection())
        {
            RebuildVisibleFileTree();
            return true;
        }

        if (descendants.Count > 0)
        {
            if (expand)
                _visibleFileTreeNodes.InsertSubtree(index + 1, descendants.ToArray());
            else
                _visibleFileTreeNodes.RemoveSubtree(index + 1, descendants.Count);
        }
        if (OwnsToggle()) ResetVisibleContents();
        if (OwnsToggle()) RetireInvisibleFileTreeDirectoryLoads();
        return true;

        bool OwnsToggle() => OwnsFileTreeReload(owner) && ReferenceEquals(_fileTreeDirectoryLoadSurface, surface) &&
            IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsImportedPreview && !IsFileContentSearchMode &&
            !IsFileTreeRefreshOverBudget &&
            string.IsNullOrWhiteSpace(FileTreeSearchQuery) && _fileMentionDrag is null &&
            ReferenceEquals(_selectedFileTreeNode, folder);

        bool Collect(FileTreeNode parent)
        {
            foreach (var child in parent.Children)
            {
                if (child.Depth != parent.Depth + 1 || !unique.Add(child) ||
                    descendants.Count == LocalFileTreeRemovalPlan.MaxEntries || child.Depth > 64)
                    return false;
                descendants.Add(child);
                if (child.IsDirectory && child.IsExpanded && !Collect(child)) return false;
            }
            return true;
        }

        bool MatchesCachedChildren(FileTreeNode parent, ref int offset)
        {
            foreach (var child in parent.Children)
            {
                if (offset == descendants.Count || !ReferenceEquals(descendants[offset++], child)) return false;
                if (child.IsDirectory && child.IsExpanded && !MatchesCachedChildren(child, ref offset)) return false;
            }
            return true;
        }

        bool MatchesProjection()
        {
            var rows = VisibleFileTreeNodes;
            if ((uint)index >= (uint)rows.Count || !ReferenceEquals(rows[index], folder)) return false;
            var first = index + 1;
            if (expand)
                return (first == rows.Count || rows[first].Depth <= folder.Depth) && !rows.Any(unique.Contains);
            if (descendants.Count > rows.Count - first) return false;
            for (var i = 0; i < descendants.Count; i++)
                if (!ReferenceEquals(rows[first + i], descendants[i])) return false;
            var after = first + descendants.Count;
            return after == rows.Count || rows[after].Depth <= folder.Depth;
        }
    }

    private bool TryApplyOwnedFileTreeDelta(FileTreeReloadOwner owner,
        IReadOnlyDictionary<string, IReadOnlyList<LocalFileTreeEntry>> listings, HashSet<string> ignoredNames,
        bool hasGitMarker, bool directoryReadsIdle)
    {
        if (!OwnsFileTreeReload(owner) || !owner.HasSnapshot || !IsRightPanelOpen || !IsFilesTab ||
            !IsFileTreeVisible || !string.IsNullOrWhiteSpace(FileTreeSearchQuery) || _fileMentionDrag is not null ||
            hasGitMarker != (_fileTreeDecorationLifetime is not null) || !_gitignoreNames.SetEquals(ignoredNames) ||
            listings.Count > LocalFileTreeRemovalPlan.MaxDirectories) return false;
        var unchanged = directoryReadsIdle && !hasGitMarker && !IsFileContentSearchMode && !IsImportedPreview;
        var folders = new Dictionary<string, (string Full, List<FileTreeNode> Nodes, FileTreeNode? Folder)>(StringComparer.Ordinal);
        var pending = new Queue<(string Relative, string Full, List<FileTreeNode> Nodes, FileTreeNode? Folder)>();
        pending.Enqueue(("", owner.Root, _fileTreeRoots, null));
        var total = 0;
        while (pending.TryDequeue(out var folder))
        {
            if (folders.Count >= LocalFileTreeRemovalPlan.MaxDirectories ||
                folder.Nodes.Count > LocalFileTreeRemovalPlan.MaxEntries - total ||
                !folders.TryAdd(folder.Relative, (folder.Full, folder.Nodes, folder.Folder))) return false;
            total += folder.Nodes.Count;
            IReadOnlyList<LocalFileTreeEntry>? entries = null;
            if (unchanged && (!listings.TryGetValue(folder.Relative, out entries) || entries.Count != folder.Nodes.Count))
                unchanged = false;
            for (var index = 0; index < folder.Nodes.Count; index++)
            {
                var node = folder.Nodes[index];
                if (unchanged)
                {
                    var entry = entries![index];
                    unchanged = node.Name == entry.Name && node.FullPath == entry.FullPath &&
                        node.RelativePath == entry.RelativePath && node.IsDirectory == entry.IsDirectory &&
                        !node.HasDirectoryLoadError && !node.IsDirectoryLoading &&
                        (!node.IsDirectory || !node.IsExpanded || node.ChildrenLoaded);
                }
                if (node.IsDirectory && node.ChildrenLoaded)
                    pending.Enqueue((node.RelativePath, node.FullPath, node.Children, node));
            }
        }

        var visibleIndex = 0;
        if (unchanged && folders.Count == listings.Count && MatchesVisible(_fileTreeRoots) &&
            visibleIndex == VisibleFileTreeNodes.Count &&
            (_selectedFileTreeNode is null || VisibleFileTreeNodes.Contains(_selectedFileTreeNode)))
        {
            // File bytes may have changed even though their paths did not.
            ResetVisibleContents();
            return true;
        }

        var prior = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(folders.Count, StringComparer.Ordinal);
        foreach (var (key, folder) in folders)
            prior.Add(key, folder.Nodes.Select(node =>
                new LocalFileTreeEntry(node.Name, node.FullPath, node.RelativePath, node.IsDirectory)).ToArray());

        var removal = LocalFileTreeRemovalPlan.TryCreate(prior, listings);
        var addition = removal is null && !IsFileContentSearchMode && !IsImportedPreview
            ? LocalFileTreeAdditionPlan.TryCreate(prior, listings) : null;
        var replacement = removal is null && addition is null && directoryReadsIdle &&
            !IsFileContentSearchMode && !IsImportedPreview
            ? LocalFileTreeLeafReplacementPlan.TryCreate(prior, listings) : null;
        if (removal is null && addition is null && replacement is null) return false;

        // Validate the flattened view before a single collection event. No
        // inferred edits to a stale search, expansion or recycled presentation.
        var visible = new List<FileTreeNode>();
        AddVisible(_fileTreeRoots);
        if (!visible.SequenceEqual(VisibleFileTreeNodes)) return false;
        if (addition is not null) return ApplyAddition(addition);
        if (replacement is not null) return ApplyReplacement(replacement);
        if (removal is not { } plan || !folders.TryGetValue(plan.ParentRelativePath, out var parent) ||
            (uint)plan.ChildIndex >= (uint)parent.Nodes.Count ||
            parent.Nodes[plan.ChildIndex] is not { } target ||
            target.IsDirectory != plan.IsDirectory || target.RelativePath != plan.SubtreeRelativePath) return false;
        if (!plan.IsDirectory && (IsFileContentSearchMode || IsImportedPreview)) return false;

        var first = visible.IndexOf(target);
        var length = 0;
        if (first >= 0)
        {
            length = 1;
            if (plan.IsDirectory)
                while (first + length < visible.Count && visible[first + length].Depth > target.Depth) length++;
            else if (first + length < visible.Count && visible[first + length].Depth > target.Depth)
                return false; // A leaf cannot own a visible subtree.
        }

        RetireDecoration();
        parent.Nodes.RemoveAt(plan.ChildIndex);
        if (first >= 0)
        {
            if (_selectedFileTreeNode is { } selected && visible.GetRange(first, length).Contains(selected))
                SelectFileTreeNode(null);
            _visibleFileTreeNodes.RemoveSubtree(first, length);
        }
        FinishDelta();
        return true;

        bool ApplyReplacement(LocalFileTreeLeafReplacement replace)
        {
            if (!OwnsFileTreeReload(owner) || !folders.TryGetValue(replace.ParentRelativePath, out var folder) ||
                (uint)replace.ChildIndex >= (uint)folder.Nodes.Count ||
                folder.Nodes[replace.ChildIndex] is not { IsDirectory: false } oldLeaf ||
                oldLeaf.Name != replace.Previous.Name || oldLeaf.FullPath != replace.Previous.FullPath ||
                oldLeaf.RelativePath != replace.Previous.RelativePath || oldLeaf.Children.Count != 0 ||
                oldLeaf.IsSelected || ReferenceEquals(_selectedFileTreeNode, oldLeaf) ||
                _selectedFileTreeNode is { } activeSelection && !visible.Contains(activeSelection) ||
                folders.Values.Any(item => item.Nodes.Any(node => node.IsDirectoryLoading ||
                    node.HasDirectoryLoadError || node.IsDirectory && node.IsExpanded && !node.ChildrenLoaded)))
                return false;

            // The old leaf is only an absent listing row, not a proof of an
            // on-disk rename or identity. If it was selected use the normal
            // full refresh to clear that selection, never transfer it.
            var leafIndex = visible.IndexOf(oldLeaf);
            var parentFolder = folder.Folder;
            var parentVisible = parentFolder is null || visible.Contains(parentFolder) && parentFolder.IsExpanded;
            if ((leafIndex >= 0) != parentVisible ||
                leafIndex >= 0 && leafIndex + 1 < visible.Count && visible[leafIndex + 1].Depth > oldLeaf.Depth)
                return false;
            var entry = replace.Current;
            var newLeaf = CreateUnfilteredFileTreeNode(entry.Name, entry.FullPath, entry.RelativePath,
                directory: false, depth: oldLeaf.Depth);
            RetireDecoration();
            folder.Nodes[replace.ChildIndex] = newLeaf;
            if (leafIndex >= 0) _visibleFileTreeNodes[leafIndex] = newLeaf;
            if (OwnsFileTreeReload(owner)) FinishDelta();
            return true;
        }

        bool ApplyAddition(LocalFileTreeAddition insert)
        {
            if (!folders.TryGetValue(insert.ParentRelativePath, out var folder) || insert.Entries.Count == 0 ||
                (uint)insert.ChildIndex > (uint)folder.Nodes.Count) return false;

            var directory = folder.Folder;
            var depth = directory is null ? 0 : directory.Depth + 1;
            var folderIndex = directory is null ? -1 : visible.IndexOf(directory);
            int? insertAt = null;
            if (directory is null || folderIndex >= 0 && directory.IsExpanded)
            {
                if (insert.ChildIndex < folder.Nodes.Count)
                {
                    var next = visible.IndexOf(folder.Nodes[insert.ChildIndex]);
                    if (next <= folderIndex) return false;
                    insertAt = next;
                }
                else if (folder.Nodes.Count > 0)
                {
                    var previous = visible.IndexOf(folder.Nodes[^1]);
                    if (previous <= folderIndex) return false;
                    var afterSubtree = previous + 1;
                    while (afterSubtree < visible.Count && visible[afterSubtree].Depth > depth) afterSubtree++;
                    insertAt = afterSubtree;
                }
                else insertAt = folderIndex + 1;
            }

            // Unchanged nodes, including mounted selection and expanded
            // relatives, keep their identities. Added directories start lazy.
            var added = insert.Entries.Select(entry => CreateUnfilteredFileTreeNode(
                entry.Name, entry.FullPath, entry.RelativePath, entry.IsDirectory, depth)).ToArray();
            RetireDecoration();
            folder.Nodes.InsertRange(insert.ChildIndex, added);
            if (insertAt is { } index) _visibleFileTreeNodes.InsertSubtree(index, added);
            FinishDelta();
            return true;
        }

        void RetireDecoration()
        {
            CancelFileTreeDecoration();
            if (hasGitMarker)
                _fileTreeDecorationLifetime = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        }

        void FinishDelta()
        {
            ResetVisibleContents();
            foreach (var key in listings.Keys)
            {
                var retained = folders[key];
                RequestFileTreeDecoration(owner.Root, retained.Full, retained.Nodes);
            }
        }

        bool MatchesVisible(List<FileTreeNode> siblings)
        {
            foreach (var node in siblings)
            {
                if (visibleIndex >= VisibleFileTreeNodes.Count ||
                    !ReferenceEquals(node, VisibleFileTreeNodes[visibleIndex++])) return false;
                if (node.IsDirectory && node.IsExpanded && !MatchesVisible(node.Children)) return false;
            }
            return true;
        }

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
