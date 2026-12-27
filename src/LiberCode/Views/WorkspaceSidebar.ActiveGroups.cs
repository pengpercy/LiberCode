using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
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

    private sealed record HeadingJoin(MainWindowViewModel Owner, Window Host, Button Source, ToggleButton Header,
        MainWindowViewModel.SidebarGroupHeadingJoin Intent, Visual[] VisibilityOwners);
    private HeadingJoin? _sidebarHeadingJoin;
    private ToggleButton? _sidebarHeadingJoinPreview;

    private void InitializeSidebarHeadingJoin()
    {
        DetachedFromVisualTree += (_, _) => ClearSidebarHeadingJoin();
        DataContextChanged += (_, _) => ClearSidebarHeadingJoin();
    }

    private void InitializeSidebarGroupHeadingDrop(object? sender, RoutedEventArgs args)
    {
        if (sender is not ToggleButton header || header.Tag is true) return;
        header.Tag = true;
        DragDrop.SetAllowDrop(header, true);
        header.AddHandler(DragDrop.DragOverEvent, PreviewSidebarHeadingJoin);
        header.AddHandler(DragDrop.DropEvent, DropSidebarHeadingJoin);
        header.AddHandler(DragDrop.DragLeaveEvent, (control, _) =>
        {
            if (ReferenceEquals(control, _sidebarHeadingJoinPreview)) ClearSidebarHeadingJoinPreview();
        });
    }

    private void CaptureSidebarHeadingJoin(Button source, ThreadRow row)
    {
        ClearSidebarHeadingJoin();
        if (Workspace is not { } owner || TopLevel.GetTopLevel(this) is not Window host ||
            owner.CaptureAdjacentSidebarGroupHeadingJoin(row) is not { } intent) return;
        var header = this.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault(control =>
            control.Name == "SidebarActiveGroupDisclosure" && control.IsEffectivelyVisible &&
            ReferenceEquals(control.DataContext, intent.Target));
        if (header is null) { intent.Dispose(); return; }
        var join = new HeadingJoin(owner, host, source, header, intent, HeadingVisibilityOwners(source, header));
        _sidebarHeadingJoin = join;
        owner.PropertyChanged += OnHeadingJoinOwnerChanged;
        owner.Threads.CollectionChanged += OnHeadingJoinCollectionChanged;
        owner.RecentThreads.CollectionChanged += OnHeadingJoinCollectionChanged;
        owner.VisibleRecentThreads.CollectionChanged += OnHeadingJoinCollectionChanged;
        intent.Scope.Project.PropertyChanged += OnHeadingJoinOwnerChanged;
        host.Deactivated += OnHeadingJoinHostDeactivated;
        host.AddHandler(KeyDownEvent, CancelHeadingJoinOnEscape, RoutingStrategies.Tunnel, handledEventsToo: true);
        source.DetachedFromVisualTree += OnHeadingJoinSurfaceDetached;
        header.DetachedFromVisualTree += OnHeadingJoinSurfaceDetached;
        source.DataContextChanged += OnHeadingJoinSurfaceContextChanged;
        header.DataContextChanged += OnHeadingJoinSurfaceContextChanged;
        // Avalonia's effective-visibility event is internal. Observe every
        // mounted ancestor's public IsVisible property instead, so even a
        // hidden-then-restored parent retires the exact drag immediately.
        foreach (var visual in join.VisibilityOwners)
            visual.PropertyChanged += OnHeadingJoinSurfaceChanged;
        if (!OwnsSidebarHeadingJoinSurface(join)) ClearSidebarHeadingJoin();
    }

    private void ClearSidebarHeadingJoinPreview()
    {
        var preview = _sidebarHeadingJoinPreview;
        _sidebarHeadingJoinPreview = null;
        preview?.Classes.Remove("sidebarGroupJoinTarget");
    }

    private void ClearSidebarHeadingJoin(bool dispose = true)
    {
        var join = _sidebarHeadingJoin;
        _sidebarHeadingJoin = null;
        ClearSidebarHeadingJoinPreview();
        if (join is null) return;
        join.Owner.PropertyChanged -= OnHeadingJoinOwnerChanged;
        join.Owner.Threads.CollectionChanged -= OnHeadingJoinCollectionChanged;
        join.Owner.RecentThreads.CollectionChanged -= OnHeadingJoinCollectionChanged;
        join.Owner.VisibleRecentThreads.CollectionChanged -= OnHeadingJoinCollectionChanged;
        join.Intent.Scope.Project.PropertyChanged -= OnHeadingJoinOwnerChanged;
        join.Host.Deactivated -= OnHeadingJoinHostDeactivated;
        join.Host.RemoveHandler(KeyDownEvent, CancelHeadingJoinOnEscape);
        join.Source.DetachedFromVisualTree -= OnHeadingJoinSurfaceDetached;
        join.Header.DetachedFromVisualTree -= OnHeadingJoinSurfaceDetached;
        join.Source.DataContextChanged -= OnHeadingJoinSurfaceContextChanged;
        join.Header.DataContextChanged -= OnHeadingJoinSurfaceContextChanged;
        foreach (var visual in join.VisibilityOwners)
            visual.PropertyChanged -= OnHeadingJoinSurfaceChanged;
        if (dispose) join.Intent.Dispose();
    }

    private void OnHeadingJoinOwnerChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_sidebarHeadingJoin is { } join && (ReferenceEquals(sender, join.Intent.Scope.Project) ||
            args.PropertyName is nameof(MainWindowViewModel.SidebarActiveGroupSections) or
                nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ActiveThread) ||
            !OwnsSidebarHeadingJoinSurface(join))) ClearSidebarHeadingJoin();
    }
    private void OnHeadingJoinCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args) => ClearSidebarHeadingJoin();
    private void OnHeadingJoinHostDeactivated(object? sender, EventArgs args) => ClearSidebarHeadingJoin();
    private void OnHeadingJoinSurfaceDetached(object? sender, VisualTreeAttachmentEventArgs args) => ClearSidebarHeadingJoin();
    private void OnHeadingJoinSurfaceContextChanged(object? sender, EventArgs args) => ClearSidebarHeadingJoin();
    private void OnHeadingJoinSurfaceChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Visual.IsVisibleProperty || args.Property == IsEffectivelyEnabledProperty)
            ClearSidebarHeadingJoin();
    }
    private void CancelHeadingJoinOnEscape(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None) ClearSidebarHeadingJoin();
    }

    private static Visual[] HeadingVisibilityOwners(Button source, ToggleButton header) =>
        source.GetSelfAndVisualAncestors().Concat(header.GetSelfAndVisualAncestors())
            .Distinct<Visual>(ReferenceEqualityComparer.Instance).ToArray();

    private bool OwnsSidebarHeadingJoinSurface(HeadingJoin join) =>
        ReferenceEquals(_sidebarHeadingJoin, join) && ReferenceEquals(Workspace, join.Owner) &&
        join.Host.IsActive && join.Host.IsVisible && IsEffectivelyVisible && IsEffectivelyEnabled &&
        ReferenceEquals(TopLevel.GetTopLevel(this), join.Host) &&
        ReferenceEquals(TopLevel.GetTopLevel(join.Source), join.Host) &&
        ReferenceEquals(TopLevel.GetTopLevel(join.Header), join.Host) &&
        this.IsVisualAncestorOf(join.Source) && this.IsVisualAncestorOf(join.Header) &&
        ReferenceEquals(join.Source.DataContext, join.Intent.Source) &&
        ReferenceEquals(join.Header.DataContext, join.Intent.Target) &&
        join.Source.IsEffectivelyVisible && join.Source.IsEffectivelyEnabled &&
        join.Header.IsEffectivelyVisible && join.Header.IsEffectivelyEnabled &&
        join.VisibilityOwners.SequenceEqual(HeadingVisibilityOwners(join.Source, join.Header),
            ReferenceEqualityComparer.Instance) && join.Owner.OwnsSidebarGroupRankScope(join.Intent.Scope);

    private bool OwnsSidebarHeadingJoin(HeadingJoin join, ToggleButton header, DragEventArgs args) =>
        ReferenceEquals(header, join.Header) && OwnsSidebarHeadingJoinSurface(join) &&
        new Rect(header.Bounds.Size).Contains(args.GetPosition(header));

    private void PreviewSidebarHeadingJoin(object? sender, DragEventArgs args)
    {
        var join = _sidebarHeadingJoin;
        // This mounted disclosure owns app session drags even after their
        // private heading intent has retired. Do not report the platform's
        // incoming Move for a rejected route, or intercept unrelated data.
        if (HasSessionData(args.DataTransfer) != true) return;
        ClearSidebarHeadingJoinPreview();
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        if (sender is not ToggleButton header || join is null || !ReferenceEquals(_sidebarHeadingJoin, join) ||
            ResolveRowDrop(args.DataTransfer, consume: false) is not { } source ||
            !ReferenceEquals(source, join.Intent.Source.Thread) || !OwnsSidebarHeadingJoin(join, header, args)) return;
        _sidebarHeadingJoinPreview = header;
        header.Classes.Add("sidebarGroupJoinTarget");
        if (ReferenceEquals(_sidebarHeadingJoinPreview, header) && OwnsSidebarHeadingJoin(join, header, args))
            args.DragEffects = DragDropEffects.Move;
        else ClearSidebarHeadingJoinPreview();
    }

    private void DropSidebarHeadingJoin(object? sender, DragEventArgs args)
    {
        var previous = _sidebarHeadingJoinPreview;
        var join = _sidebarHeadingJoin;
        if (HasSessionData(args.DataTransfer) != true) return;
        ClearSidebarHeadingJoinPreview();
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        if (sender is not ToggleButton header || !ReferenceEquals(header, previous) ||
            join is null || !ReferenceEquals(_sidebarHeadingJoin, join) ||
            ResolveRowDrop(args.DataTransfer, consume: true) is not { } source ||
            !ReferenceEquals(source, join.Intent.Source.Thread) || !OwnsSidebarHeadingJoin(join, header, args)) return;
        // Retire visual subscriptions before the commit refreshes group
        // membership. The exact single-use intent, no longer reachable from
        // native events, transfers only to this synchronous commit.
        ClearSidebarHeadingJoin(dispose: false);
        if (join.Owner.CommitAdjacentSidebarGroupHeadingJoin(join.Intent))
            args.DragEffects = DragDropEffects.Move;
    }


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
