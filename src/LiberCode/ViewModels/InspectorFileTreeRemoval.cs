using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    // A range Add is published as one coherent collection event. Native tree
    // operations requested by Count/Item[]/Add subscribers are replayed after
    // that event, never while its original indices are still being delivered.
    private List<Action>? _fileTreeRangeDeferred;

    private bool DeferFileTreeRangeMutation(Action replay)
    {
        if (_fileTreeRangeDeferred is not { } deferred) return false;
        var visit = ComposerDraftVisit;
        var project = CurrentProject;
        var root = InspectorWorkingDirectory;
        var context = ComposerContextId;
        var owner = _fileTreeReload;
        deferred.Add(() =>
        {
            if (ComposerDraftVisit == visit && ReferenceEquals(CurrentProject, project) &&
                ComposerContextId == context && InspectorWorkingDirectory == root &&
                ReferenceEquals(_fileTreeReload, owner) && !IsOrchestrationClosing)
                replay();
        });
        return true;
    }

    private sealed class VisibleFileTreeCollection : ObservableCollection<FileTreeNode>
    {
        private long _mutationEpoch;

        // Track ordinary collection edits too. This is not an invitation for
        // external subscribers to mutate observable collections recursively;
        // it prevents a stale Add notification if one does so while Count or
        // Item[] notifications are being delivered.
        protected override void ClearItems() { ++_mutationEpoch; base.ClearItems(); }
        protected override void InsertItem(int index, FileTreeNode item) { ++_mutationEpoch; base.InsertItem(index, item); }
        protected override void RemoveItem(int index) { ++_mutationEpoch; base.RemoveItem(index); }
        protected override void SetItem(int index, FileTreeNode item) { ++_mutationEpoch; base.SetItem(index, item); }
        protected override void MoveItem(int oldIndex, int newIndex) { ++_mutationEpoch; base.MoveItem(oldIndex, newIndex); }

        public bool InsertOwnedSubtree(int index, FileTreeNode[] nodes, Func<bool> stillOwnsProjection)
        {
            CheckReentrancy();
            var epoch = ++_mutationEpoch;
            if (Items is List<FileTreeNode> rows) rows.InsertRange(index, nodes);
            else for (var i = 0; i < nodes.Length; i++) Items.Insert(index + i, nodes[i]);
            return PublishOwnedRange(epoch, NotifyCollectionChangedAction.Add, nodes, index, stillOwnsProjection);
        }

        public bool RemoveOwnedSubtree(int index, FileTreeNode[] nodes, Func<bool> stillOwnsProjection)
        {
            CheckReentrancy();
            var epoch = ++_mutationEpoch;
            if (Items is List<FileTreeNode> rows) rows.RemoveRange(index, nodes.Length);
            else for (var i = index + nodes.Length - 1; i >= index; i--) Items.RemoveAt(i);
            return PublishOwnedRange(epoch, NotifyCollectionChangedAction.Remove, nodes, index, stillOwnsProjection);
        }

        private bool PublishOwnedRange(long epoch, NotifyCollectionChangedAction action, FileTreeNode[] nodes,
            int index, Func<bool> stillOwnsProjection)
        {
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            if (epoch != _mutationEpoch || !stillOwnsProjection()) return RetireStaleRange();
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            if (epoch != _mutationEpoch || !stillOwnsProjection()) return RetireStaleRange();
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(action, nodes, index));
            return epoch == _mutationEpoch;

            bool RetireStaleRange()
            {
                // No stale original-index range event. If a Count/Item[] callback
                // retired the owner without replacing the collection yet,
                // remove its old rows before publishing Reset; the deferred
                // new-owner load will then populate its own fresh projection.
                // Never clear a collection that was already edited/replaced
                // by a nested callback (its epoch would be different).
                if (epoch == _mutationEpoch && !stillOwnsProjection())
                {
                    ++_mutationEpoch;
                    Items.Clear();
                    OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
                    OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                }
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
                return false;
            }
        }
        public void InsertSubtree(int index, FileTreeNode[] nodes)
        {
            CheckReentrancy();
            ++_mutationEpoch;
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
            ++_mutationEpoch;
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
        var batch = removal is null && addition is null && replacement is null &&
            directoryReadsIdle && !hasGitMarker && !IsFileContentSearchMode && !IsImportedPreview
            ? LocalFileTreeAdditionPlan.TryCreateSiblingFileBatch(prior, listings) : null;
        var removalBatch = removal is null && addition is null && replacement is null && batch is null &&
            directoryReadsIdle && !hasGitMarker && !IsFileContentSearchMode && !IsImportedPreview
            ? LocalFileTreeRemovalPlan.TryCreateSiblingBatch(prior, listings) : null;
        if (removal is null && addition is null && replacement is null && batch is null && removalBatch is null) return false;

        // Validate the flattened view before a single collection event. No
        // inferred edits to a stale search, expansion or recycled presentation.
        var visible = new List<FileTreeNode>();
        AddVisible(_fileTreeRoots);
        if (!visible.SequenceEqual(VisibleFileTreeNodes)) return false;
        if (addition is not null) return ApplyAddition(addition);
        if (batch is not null) return ApplySiblingBatch(batch);
        if (removalBatch is not null) return ApplySiblingRemovalBatch(removalBatch);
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

        bool ApplySiblingRemovalBatch(IReadOnlyList<LocalFileTreeRemoval> removals)
        {
            if (!OwnsFileTreeReload(owner) || owner.Sequence.IsPending) return true;
            var surface = _fileTreeDirectoryLoadSurface;
            if (surface is null || !OwnsBatch() || folders.Values.Any(item => item.Nodes.Any(node =>
                node.IsDirectoryLoading || node.HasDirectoryLoadError ||
                node.IsDirectory && node.IsExpanded && !node.ChildrenLoaded))) return false;
            if (!folders.TryGetValue(removals[0].ParentRelativePath, out var folder) ||
                folder.Folder is { IsExpanded: false } ||
                folder.Folder is { } parentNode && !visible.Contains(parentNode)) return false;

            var expectedFolders = folders.ToDictionary(item => item.Key,
                item => item.Value.Nodes.ToList(), StringComparer.Ordinal);
            var expectedVisible = visible.ToList();
            var expectedExpanded = folders.Values.Where(item => item.Folder is not null)
                .ToDictionary(item => item.Folder!, item => item.Folder!.IsExpanded);
            var planned = new List<(int ChildIndex, int VisibleIndex, FileTreeNode[] Nodes)>();
            var lastEnd = -1;
            foreach (var remove in removals.OrderBy(item => item.ChildIndex))
            {
                if (remove.ParentRelativePath != removals[0].ParentRelativePath ||
                    (uint)remove.ChildIndex >= (uint)folder.Nodes.Count) return false;
                var node = folder.Nodes[remove.ChildIndex];
                if (node.RelativePath != remove.SubtreeRelativePath || node.IsDirectory != remove.IsDirectory) return false;
                var first = visible.IndexOf(node);
                if (first < 0 || first < lastEnd) return false;
                var length = 1;
                while (first + length < visible.Count && visible[first + length].Depth > node.Depth)
                {
                    if (!node.IsDirectory) return false;
                    length++;
                }
                var rows = visible.GetRange(first, length).ToArray();
                // Selection retirement belongs to the ordinary full refresh;
                // never transfer selection to a newly exposed sibling.
                if (rows.Any(row => row.IsSelected || ReferenceEquals(row, _selectedFileTreeNode))) return false;
                planned.Add((remove.ChildIndex, first, rows));
                lastEnd = first + length;
            }
            if (!MatchesExpected()) { ResumeAfterInterruption(); return true; }
            foreach (var item in planned.OrderByDescending(item => item.VisibleIndex))
            {
                if (!MatchesExpected()) { ResumeAfterInterruption(); return true; }
                if (item.Nodes.Any(row => row.IsSelected || ReferenceEquals(row, _selectedFileTreeNode)))
                { ResumeAfterInterruption(); return true; }
                folder.Nodes.RemoveAt(item.ChildIndex);
                expectedFolders[removals[0].ParentRelativePath].RemoveAt(item.ChildIndex);
                expectedVisible.RemoveRange(item.VisibleIndex, item.Nodes.Length);
                var deferred = new List<Action>();
                _fileTreeRangeDeferred = deferred;
                bool published;
                try
                {
                    published = _visibleFileTreeNodes.RemoveOwnedSubtree(item.VisibleIndex, item.Nodes,
                        () => OwnsFileTreeReload(owner) && ReferenceEquals(_fileTreeDirectoryLoadSurface, surface));
                }
                finally
                {
                    _fileTreeRangeDeferred = null;
                    foreach (var action in deferred) action();
                }
                if (!published || deferred.Count != 0 || !MatchesExpected())
                { ResumeAfterInterruption(); return true; }
            }
            if (OwnsBatch()) ResetVisibleContents();
            return true;

            bool OwnsBatch() => OwnsFileTreeReload(owner) && !owner.Sequence.IsPending &&
                ReferenceEquals(_fileTreeDirectoryLoadSurface, surface) && _fileTreeRangeDeferred is null &&
                _fileTreeDirectoryLoads.Count == 0 && IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsImportedPreview &&
                !IsFileContentSearchMode && !IsFileTreeRefreshOverBudget &&
                string.IsNullOrWhiteSpace(FileTreeSearchQuery) && _fileMentionDrag is null;

            bool MatchesExpected() => OwnsBatch() &&
                ReferenceEquals(folders[""].Nodes, _fileTreeRoots) &&
                expectedFolders.All(pair => folders[pair.Key].Nodes.SequenceEqual(pair.Value, ReferenceEqualityComparer.Instance)) &&
                expectedVisible.SequenceEqual(VisibleFileTreeNodes, ReferenceEqualityComparer.Instance) &&
                (_selectedFileTreeNode is { } selected
                    ? expectedVisible.Contains(selected) && selected.IsSelected &&
                        expectedVisible.Count(node => node.IsSelected) == 1
                    : !expectedVisible.Any(node => node.IsSelected)) &&
                expectedExpanded.All(pair => pair.Key.ChildrenLoaded && pair.Key.IsExpanded == pair.Value &&
                    !pair.Key.IsDirectoryLoading && !pair.Key.HasDirectoryLoadError);

            void ResumeAfterInterruption()
            {
                if (OwnsFileTreeReload(owner) && !owner.Sequence.IsPending) RequestFileTreeReload(owner);
            }
        }

        bool ApplySiblingBatch(IReadOnlyList<LocalFileTreeAddition> additions)
        {
            // All target offsets are computed only from the original complete
            // logical and visible projection. This local-only branch excludes
            // Git decoration and lazy/failed/hidden target directories.
            if (!OwnsFileTreeReload(owner) || owner.Sequence.IsPending) return true;
            var surface = _fileTreeDirectoryLoadSurface;
            if (surface is null || !OwnsBatch() || folders.Values.Any(item => item.Nodes.Any(node =>
                node.IsDirectoryLoading || node.HasDirectoryLoadError ||
                node.IsDirectory && node.IsExpanded && !node.ChildrenLoaded))) return false;

            var expectedFolders = folders.ToDictionary(item => item.Key,
                item => item.Value.Nodes.ToList(), StringComparer.Ordinal);
            var expectedVisible = visible.ToList();
            var expectedExpanded = folders.Values.Where(folder => folder.Folder is not null)
                .ToDictionary(folder => folder.Folder!, folder => folder.Folder!.IsExpanded);
            var planned = new List<(List<FileTreeNode> Siblings, string Parent, int ChildIndex,
                int VisibleIndex, FileTreeNode[] Nodes)>();
            var offsets = new HashSet<int>();
            foreach (var insert in additions)
            {
                if (!folders.TryGetValue(insert.ParentRelativePath, out var folder) ||
                    folder.Folder is not { IsExpanded: true, ChildrenLoaded: true } directory ||
                    (uint)insert.ChildIndex > (uint)folder.Nodes.Count) return false;
                var folderIndex = visible.IndexOf(directory);
                if (folderIndex < 0) return false;
                var depth = directory.Depth + 1;
                // Same parent: add before the next original child, or after
                // the last original child and its complete visible subtree.
                int index;
                if (insert.ChildIndex < folder.Nodes.Count)
                    index = visible.IndexOf(folder.Nodes[insert.ChildIndex]);
                else if (folder.Nodes.Count == 0) index = folderIndex + 1;
                else
                {
                    index = visible.IndexOf(folder.Nodes[^1]);
                    if (index <= folderIndex) return false;
                    index++;
                    while (index < visible.Count && visible[index].Depth > depth) index++;
                }
                if (index <= folderIndex || index > visible.Count || !offsets.Add(index)) return false;
                var added = insert.Entries.Select(entry => CreateUnfilteredFileTreeNode(
                    entry.Name, entry.FullPath, entry.RelativePath, directory: false, depth: depth)).ToArray();
                planned.Add((folder.Nodes, insert.ParentRelativePath, insert.ChildIndex, index, added));
            }

            if (!MatchesExpected()) { ResumeAfterInterruption(); return true; }
            // An earlier physical offset cannot be shifted by a later insert.
            // Distinct original offsets remain valid for noncontiguous runs
            // in one folder as well as across sibling folders.
            foreach (var item in planned.OrderByDescending(item => item.VisibleIndex))
            {
                if (!MatchesExpected()) { ResumeAfterInterruption(); return true; }
                item.Siblings.InsertRange(item.ChildIndex, item.Nodes);
                expectedFolders[item.Parent].InsertRange(item.ChildIndex, item.Nodes);
                expectedVisible.InsertRange(item.VisibleIndex, item.Nodes);
                var deferred = new List<Action>();
                _fileTreeRangeDeferred = deferred;
                bool published;
                try
                {
                    // A same-owner pending newer scan still receives this
                    // already-inserted coherent range; a retired owner must
                    // never emit its old Add after either property callback.
                    published = _visibleFileTreeNodes.InsertOwnedSubtree(item.VisibleIndex, item.Nodes,
                        () => OwnsFileTreeReload(owner) && ReferenceEquals(_fileTreeDirectoryLoadSurface, surface));
                }
                finally
                {
                    _fileTreeRangeDeferred = null;
                    // Only exact still-live routes replay. A nested owner
                    // change cannot apply an old deferred projection.
                    foreach (var action in deferred) action();
                }
                if (!published || deferred.Count != 0) { ResumeAfterInterruption(); return true; }
                // Collection notifications can run arbitrary UI callbacks
                // (including a new scan or projection). Never apply another
                // offset from the old snapshot after any such intervention.
                if (!MatchesExpected()) { ResumeAfterInterruption(); return true; }
            }
            if (OwnsBatch()) ResetVisibleContents();
            return true;

            bool OwnsBatch() => OwnsFileTreeReload(owner) && !owner.Sequence.IsPending &&
                ReferenceEquals(_fileTreeDirectoryLoadSurface, surface) && _fileTreeRangeDeferred is null &&
                _fileTreeDirectoryLoads.Count == 0 && IsRightPanelOpen && IsFilesTab && IsFileTreeVisible && !IsImportedPreview &&
                !IsFileContentSearchMode && !IsFileTreeRefreshOverBudget &&
                string.IsNullOrWhiteSpace(FileTreeSearchQuery) && _fileMentionDrag is null;

            bool MatchesExpected() => OwnsBatch() &&
                ReferenceEquals(folders[""].Nodes, _fileTreeRoots) &&
                expectedFolders.All(pair => folders[pair.Key].Nodes.SequenceEqual(pair.Value, ReferenceEqualityComparer.Instance)) &&
                expectedVisible.SequenceEqual(VisibleFileTreeNodes, ReferenceEqualityComparer.Instance) &&
                CoherentSelection() && expectedExpanded.All(pair => pair.Key.ChildrenLoaded && pair.Key.IsExpanded == pair.Value &&
                    !pair.Key.IsDirectoryLoading && !pair.Key.HasDirectoryLoadError);

            // A newer selected row is allowed, never overwritten. Refuse
            // remaining old offsets if the actual selection no longer belongs
            // to the exact visible projection or has conflicting flags.
            bool CoherentSelection() => _selectedFileTreeNode is { } selected
                ? expectedVisible.Contains(selected) && selected.IsSelected &&
                    expectedVisible.Count(node => node.IsSelected) == 1
                : !expectedVisible.Any(node => node.IsSelected);

            void ResumeAfterInterruption()
            {
                // A newer request owns its own snapshot. If the same owner
                // merely changed presentation, schedule a fresh scan instead
                // of falling through to a full rebuild using this stale read.
                if (OwnsFileTreeReload(owner) && !owner.Sequence.IsPending)
                    RequestFileTreeReload(owner);
            }
        }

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
