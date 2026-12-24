using Avalonia;
using LiberCode.Core.Git;

namespace LiberCode.ViewModels;

public sealed record DiffJumpRow(ChangedFileNode<DiffFileGroupViewModel> Node)
{
    public bool IsDirectory => Node.File is null;
    public bool CanCollapse { get; init; }
    public bool IsExpanded { get; init; } = true;
    public bool ShowStaticDirectory => IsDirectory && !CanCollapse;
    internal int Request { get; init; }
    internal long Visit { get; init; }
    public DiffFileGroupViewModel? File => Node.File;
    public Thickness Indent => new(Math.Min(Node.Depth, 8) * 12, 0, 0, 0);
    public string AddedLabel => Node.LineCountsUnavailable ? "—" : $"+{Node.Added}";
    public string RemovedLabel => Node.LineCountsUnavailable ? "" : $"-{Node.Removed}";
}

public sealed partial class DiffFileGroupViewModel
{
    public string JumpFileName => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
}

public sealed partial class MainWindowViewModel
{
    private bool _diffFolderCollapseMode;
    private const int DiffJumpFolderCapacity = 1024;
    private readonly HashSet<(DiffDisclosureScope Scope, string Path)> _collapsedDiffJumpFolders = [];

    // This option affects the existing file-jump tree only, not Changes body
    // visibility, navigation targets, or the authoritative workspace diff.
    public bool DiffFolderCollapseMode
    {
        get => _diffFolderCollapseMode;
        set
        {
            if (SetProperty(ref _diffFolderCollapseMode, value)) OnPropertyChanged(nameof(DiffJumpRows));
        }
    }

    private IReadOnlyList<ChangedFileNode<DiffFileGroupViewModel>> BuildDiffJumpNodes() =>
        ChangedFileTree.Build(InspectorDiffFiles.Where(row => row.IsShown)
            .Select(row => (row.RelativePath, row.DisplayAddedLines, row.DisplayRemovedLines, row)),
            static row => row.LineCountsUnavailable);

    public IReadOnlyList<DiffJumpRow> DiffJumpRows
    {
        get
        {
            var nodes = BuildDiffJumpNodes();
            if (!DiffFolderCollapseMode || _diffProjectionScope is not { } scope)
                return nodes.Select(node => new DiffJumpRow(node)).ToArray();

            var rows = new List<DiffJumpRow>(nodes.Count);
            int? skippedParentDepth = null;
            foreach (var node in nodes)
            {
                if (skippedParentDepth is { } depth && node.Depth > depth) continue;
                skippedParentDepth = null;
                var directory = node.File is null;
                var collapsed = directory && _collapsedDiffJumpFolders.Contains((scope, node.Path));
                rows.Add(new DiffJumpRow(node)
                {
                    CanCollapse = directory, IsExpanded = !collapsed, Request = _diffRowsRequest, Visit = ComposerDraftVisit
                });
                if (collapsed) skippedParentDepth = node.Depth;
            }
            return rows;
        }
    }

    internal int? CurrentDiffJumpFrame => HasCurrentDiffReadingRows ? _workspaceRequest : null;

    internal bool OwnsCurrentDiffJumpDirectory(DiffJumpRow row) =>
        DiffFolderCollapseMode && row.CanCollapse && DiffEntryStillCurrent() &&
        _diffProjectionScope is { } scope && scope.Conversation == ComposerContextId &&
        scope.Directory == InspectorWorkingDirectory && row.Request == _diffRowsRequest &&
        row.Visit == ComposerDraftVisit;

    internal void ToggleDiffJumpFolder(DiffJumpRow row)
    {
        if (!OwnsCurrentDiffJumpDirectory(row) || _diffProjectionScope is not { } scope ||
            !DiffJumpRows.Any(current => current.IsDirectory &&
                current.Node.Path == row.Node.Path && current.IsExpanded == row.IsExpanded)) return;
        var key = (scope, row.Node.Path);
        if (!_collapsedDiffJumpFolders.Remove(key))
        {
            if (_collapsedDiffJumpFolders.Count >= DiffJumpFolderCapacity)
                _collapsedDiffJumpFolders.Remove(_collapsedDiffJumpFolders.First());
            _collapsedDiffJumpFolders.Add(key);
        }
        OnPropertyChanged(nameof(DiffJumpRows));
    }

    // A batch affects only the currently loaded, displayed directory tree,
    // including descendants hidden by current folder folds. No filesystem
    // enumeration or diff/body requests. Stay within the existing memory cap.
    private bool TryGetDiffJumpBatch(out DiffDisclosureScope scope, out string[] paths, out bool expand)
    {
        scope = default;
        paths = [];
        expand = false;
        if (!DiffFolderCollapseMode || !DiffEntryStillCurrent() || IsImportedPreview || IsOrchestrationClosing ||
            IsViewingNativeAgent || IsOverlayOpen || IsSettingsOpen || IsModelPickerOpen ||
            CurrentDiffReadingMemoryScope is not { } memory || CurrentDiffReadingMemoryFrame is null ||
            _diffProjectionScope is not { } current || current.Conversation != ComposerContextId ||
            current.Directory != InspectorWorkingDirectory || current.CompareRef != memory.Comparison) return false;
        paths = BuildDiffJumpNodes().Where(node => node.File is null).Select(node => node.Path).ToArray();
        if (paths.Length is 0 or > DiffJumpFolderCapacity) return false;
        scope = current;
        expand = paths.Any(path => _collapsedDiffJumpFolders.Contains((current, path)));
        return true;
    }

    internal bool? DiffJumpBatchExpand =>
        TryGetDiffJumpBatch(out _, out _, out var expand) ? expand : null;

    internal void ToggleAllDiffJumpFolders(bool expectedExpand)
    {
        if (!TryGetDiffJumpBatch(out var scope, out var paths, out var expand) || expand != expectedExpand) return;
        var keys = paths.Select(path => (scope, path)).ToHashSet();
        if (expand)
            _collapsedDiffJumpFolders.ExceptWith(keys);
        else
        {
            // Evict only older/out-of-view entries if needed; never lose any
            // folder in this exact batch while populating the bounded memory.
            var additions = keys.Count(key => !_collapsedDiffJumpFolders.Contains(key));
            var evictions = Math.Max(0, _collapsedDiffJumpFolders.Count + additions - DiffJumpFolderCapacity);
            foreach (var stale in _collapsedDiffJumpFolders.Where(key => !keys.Contains(key)).Take(evictions).ToArray())
                _collapsedDiffJumpFolders.Remove(stale);
            _collapsedDiffJumpFolders.UnionWith(keys);
        }
        OnPropertyChanged(nameof(DiffJumpRows));
    }

}
