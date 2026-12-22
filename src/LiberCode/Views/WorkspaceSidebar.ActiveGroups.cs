using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private long _sidebarActiveGroupMenuEpoch;

    private void ToggleSidebarGroupDisclosure(object? sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton { DataContext: SidebarActiveGroupSection { FoldKey: { } key } section } button ||
            Workspace is not { } workspace || !button.IsEffectivelyVisible) return;
        var focused = button.IsFocused;
        var host = TopLevel.GetTopLevel(this);
        args.Handled = true;
        if (!workspace.ToggleSidebarActiveGroupFold(section))
        {
            button.SetCurrentValue(ToggleButton.IsCheckedProperty, !section.IsCollapsed);
            return;
        }
        if (!focused || host is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(workspace, Workspace) || !ReferenceEquals(host, TopLevel.GetTopLevel(this)) ||
                host.FocusManager?.GetFocusedElement() is { } focus && !ReferenceEquals(focus, button)) return;
            var current = this.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(control =>
                control.Name == "SidebarActiveGroupDisclosure" && control.IsEffectivelyVisible &&
                control.DataContext is SidebarActiveGroupSection active && active.FoldKey == key);
            current?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private bool IsGroupedActiveRankDrop(MainWindowViewModel? workspace, ThreadRow target, LiberCode.Contracts.ThreadRecord? source)
    {
        if (workspace is not { HasSidebarActiveGroupSections: true } ||
            source is not { IsPinned: false, IsSettled: false } ||
            target.Thread.IsPinned || target.Thread.IsSettled) return false;
        return workspace.VisibleRecentThreads.Any(row => ReferenceEquals(row, target)) &&
            workspace.VisibleRecentThreads.Any(row => ReferenceEquals(row.Thread, source));
    }

    private void OpenSidebarActiveGroupHeaderMenu(object? sender, ContextRequestedEventArgs args)
    {
        _sidebarActiveGroupMenuEpoch++;
        if (sender is not ToggleButton { DataContext: SidebarActiveGroupSection section, IsEffectivelyVisible: true } header ||
            Workspace is not { } workspace || TopLevel.GetTopLevel(this) is not Window owner ||
            workspace.CaptureSidebarActiveGroupRename(section) is not { } receipt) return;

        var epoch = _sidebarActiveGroupMenuEpoch;
        bool OwnsHeader() => _sidebarActiveGroupMenuEpoch == epoch && ReferenceEquals(Workspace, workspace) &&
            owner.IsVisible && ReferenceEquals(TopLevel.GetTopLevel(this), owner) && header.IsAttachedToVisualTree() &&
            header.IsEffectivelyVisible && ReferenceEquals(header.DataContext, section);
        var pointer = args.TryGetPosition(header, out _);
        var popup = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        BindThreadMenuSpaceActivation(popup);
        var rename = Add(popup, "重命名会话分组…", async () =>
        {
            if (!OwnsHeader() || section.Name is not { } before) return;
            await PreviewDialog.RenameSidebarActiveGroupAsync(owner, before, name =>
                OwnsHeader() && workspace.RenameSidebarActiveGroup(section, receipt, name));
        });
        rename.Name = "SidebarRenameActiveGroup";
        if (workspace.CaptureSidebarGroupDraftStart(section, receipt) is { } start)
        {
            var opened = false;
            var create = Add(popup, "在此分组中新建会话", async () =>
            {
                if (opened || !OwnsHeader() || workspace.CaptureSidebarGroupDraftStart(section, receipt) is not { } current ||
                    current.GroupId != start.GroupId || !ReferenceEquals(current.Store, start.Store)) return;
                opened = true;
                await PreviewDialog.StartSidebarGroupDraftAsync(owner, workspace, current);
            });
            create.Name = "SidebarNewConversationInActiveGroup";
        }
        var dissolve = Add(popup, "解散会话分组…", async () =>
        {
            if (!OwnsHeader() || section.FoldKey is not { } key || section.Name is not { } name) return;
            var count = receipt.State.Projects.First(project => project.ProjectId == key.ProjectId)
                .Members.Count(member => member.GroupId == key.GroupId);
            await PreviewDialog.ConfirmDissolveSidebarGroupAsync(owner, name, count, () =>
                OwnsHeader() && workspace.DissolveSidebarActiveGroup(section, receipt));
        });
        dissolve.Name = "SidebarDissolveActiveGroup";
        args.Handled = true;
        popup.Open(header);
        if (!pointer) rename.Focus();
    }

    private void AddSidebarActiveGroupMenu(ContextMenu menu, MainWindowViewModel workspace, Button rowButton, ThreadRow row)
    {
        if (!ReferenceEquals(rowButton.DataContext, row) ||
            TopLevel.GetTopLevel(this) is not Window owner ||
            !rowButton.IsEffectivelyVisible) return;
        var group = workspace.CaptureSidebarActiveGroupMenu(row);
        var epoch = _sidebarActiveGroupMenuEpoch;
        bool OwnsRow() => epoch == _sidebarActiveGroupMenuEpoch && ReferenceEquals(Workspace, workspace) &&
            owner.IsVisible && rowButton.IsAttachedToVisualTree() &&
            rowButton.IsEffectivelyVisible && ReferenceEquals(rowButton.DataContext, row) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner);
        if (workspace.HasRecoverableSidebarGroupDrafts(row.Project))
        {
            Add(menu, "恢复分组草稿…", async () =>
            {
                if (!OwnsRow()) return;
                await PreviewDialog.RecoverSidebarGroupDraftsAsync(owner, row.Project.Name,
                    workspace.ReadRecoverableSidebarGroupDrafts(row.Project));
            }).Name = "SidebarRecoverGroupedDrafts";
        }
        if (group is null) return;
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
