using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private MainWindowViewModel? _markWorkspace;
    private string? _markAnchor;

    private void MarkSessionRow(MainWindowViewModel workspace, Button button, ThreadRow target, KeyModifiers modifiers)
    {
        if (!ReferenceEquals(_markWorkspace, workspace) || !workspace.IsBatchSelection)
        {
            _markWorkspace = workspace;
            _markAnchor = null;
        }

        // Keep the range inside the clicked shelf and project. Taking the
        // control order also excludes filtered and collapsed rows.
        var rows = button.FindAncestorOfType<ItemsControl>()?.GetVisualDescendants()
            .OfType<Button>()
            .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("threadRow"))
            .Select(row => row.DataContext)
            .OfType<ThreadRow>()
            .Where(row => row.Thread.ProjectId == target.Thread.ProjectId)
            .Select(row => row.Thread.ThreadId)
            .Distinct(StringComparer.Ordinal).ToArray() ?? [];
        var targetId = target.Thread.ThreadId;
        if (!modifiers.HasFlag(KeyModifiers.Shift))
        {
            var active = workspace.ActiveThread?.ThreadId;
            if (!workspace.IsBatchSelection && active is not null && active != targetId && rows.Contains(active))
                workspace.MarkSidebarThreads([active, targetId]);
            else
                workspace.ToggleThreadSelection(target.Thread);
            if (workspace.SelectedThreads.Any(row => row.ThreadId == targetId))
                _markAnchor = targetId;
            return;
        }

        var anchor = workspace.IsBatchSelection ? _markAnchor : workspace.ActiveThread?.ThreadId;
        var start = anchor is null ? -1 : Array.IndexOf(rows, anchor);
        var end = Array.IndexOf(rows, targetId);
        if (start < 0 || end < 0)
        {
            workspace.MarkSidebarThreads([targetId]);
            _markAnchor = targetId;
            return;
        }
        workspace.MarkSidebarThreads(rows[Math.Min(start, end)..(Math.Max(start, end) + 1)]);
        _markAnchor = anchor;
    }
}
