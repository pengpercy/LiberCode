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

    public IReadOnlyList<DiffJumpRow> DiffJumpRows
    {
        get
        {
            var nodes = ChangedFileTree.Build(InspectorDiffFiles.Where(row => row.IsShown)
                .Select(row => (row.RelativePath, row.DisplayAddedLines, row.DisplayRemovedLines, row)),
                static row => row.LineCountsUnavailable);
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
            if (_collapsedDiffJumpFolders.Count >= 1024)
                _collapsedDiffJumpFolders.Remove(_collapsedDiffJumpFolders.First());
            _collapsedDiffJumpFolders.Add(key);
        }
        OnPropertyChanged(nameof(DiffJumpRows));
    }
}
