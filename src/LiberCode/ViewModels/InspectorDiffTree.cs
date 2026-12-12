using Avalonia;
using LiberCode.Core.Git;

namespace LiberCode.ViewModels;

public sealed record DiffJumpRow(ChangedFileNode<DiffFileGroupViewModel> Node)
{
    public bool IsDirectory => Node.File is null;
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
    public IReadOnlyList<DiffJumpRow> DiffJumpRows => ChangedFileTree.Build(InspectorDiffFiles
        .Where(row => row.IsShown)
        .Select(row => (row.RelativePath, row.DisplayAddedLines, row.DisplayRemovedLines, row)), static row => row.LineCountsUnavailable)
        .Select(node => new DiffJumpRow(node)).ToArray();
}
