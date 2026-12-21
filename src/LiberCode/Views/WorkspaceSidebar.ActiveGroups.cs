using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private long _sidebarActiveGroupMenuEpoch;

    private bool IsGroupedActiveRankDrop(MainWindowViewModel? workspace, ThreadRow target, LiberCode.Contracts.ThreadRecord? source)
    {
        if (workspace is not { HasSidebarActiveGroupSections: true } ||
            source is not { IsPinned: false, IsSettled: false } ||
            target.Thread.IsPinned || target.Thread.IsSettled) return false;
        return workspace.VisibleRecentThreads.Any(row => ReferenceEquals(row, target)) &&
            workspace.VisibleRecentThreads.Any(row => ReferenceEquals(row.Thread, source));
    }

    private void AddSidebarActiveGroupMenu(ContextMenu menu, MainWindowViewModel workspace, Button rowButton, ThreadRow row)
    {
        if (!ReferenceEquals(rowButton.DataContext, row) ||
            TopLevel.GetTopLevel(this) is not Window owner ||
            workspace.CaptureSidebarActiveGroupMenu(row) is not { } group) return;
        var epoch = _sidebarActiveGroupMenuEpoch;
        bool OwnsRow() => epoch == _sidebarActiveGroupMenuEpoch && ReferenceEquals(Workspace, workspace) &&
            owner.IsVisible && rowButton.IsAttachedToVisualTree() &&
            rowButton.IsEffectivelyVisible && ReferenceEquals(rowButton.DataContext, row) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner);
        if (!group.State.Enabled)
        {
            Add(menu, "启用会话分组（实验）", () =>
            {
                if (OwnsRow()) workspace.SetSidebarActiveGroupsEnabled(group, true);
            }).Name = "SidebarEnableActiveGroups";
            return;
        }
        Add(menu, "加入会话分组…", async () =>
        {
            if (!OwnsRow()) return;
            await PreviewDialog.EditSidebarActiveGroupAsync(owner, name =>
                OwnsRow() && workspace.AssignSidebarActiveGroup(group, name));
        }).Name = "SidebarAssignActiveGroup";
        if (group.CurrentGroup.HasValue)
            Add(menu, "移出会话分组", () =>
            {
                if (OwnsRow()) workspace.AssignSidebarActiveGroup(group, null);
            }).Name = "SidebarRemoveActiveGroup";
        Add(menu, "关闭会话分组（实验）", () =>
        {
            if (OwnsRow()) workspace.SetSidebarActiveGroupsEnabled(group, false);
        }).Name = "SidebarDisableActiveGroups";
    }
}
