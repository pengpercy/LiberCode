using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private sealed record GroupRankGrip(Grid Header, Border Grip, SidebarActiveGroupSection Section);
    private sealed record GroupRankTarget(Border Paint, SidebarActiveGroupSection Section, GroupRankGrip? Header, Visual Surface)
    {
        internal bool AtTop => Header is null;
    }
    private sealed record GroupRankPress(Window Host, MainWindowViewModel Owner,
        MainWindowViewModel.SidebarGroupRankScope Scope, GroupRankGrip Source, IPointer Pointer, Point Origin)
    {
        internal SqliteOrchestrationEngine.SidebarGroupRankDrag? Receipt { get; set; }
        internal GroupRankTarget? Target { get; set; }
        internal Border? TopMarker { get; set; }
    }
    private GroupRankPress? _groupRankPress;

    private void InitializeSidebarGroupRankDrag()
    {
        DetachedFromVisualTree += (_, _) => CancelSidebarGroupRankGrip();
        DataContextChanged += (_, _) => CancelSidebarGroupRankGrip();
        PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty && !IsVisible) CancelSidebarGroupRankGrip();
        };
    }

    private GroupRankGrip? ReadRankGrip(Border grip) =>
        grip.GetVisualParent() is Grid { Name: "SidebarActiveGroupRankHeader" } header &&
        grip.DataContext is SidebarActiveGroupSection section && ReferenceEquals(header.DataContext, section)
            ? new(header, grip, section) : null;

    private bool MountedRankGrip(GroupRankPress press, GroupRankGrip handle) =>
        IsEffectivelyVisible && press.Host.IsActive && ReferenceEquals(DataContext, press.Owner) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), press.Host) &&
        this.IsVisualAncestorOf(handle.Header) && ReferenceEquals(handle.Grip.GetVisualParent(), handle.Header) &&
        handle.Grip.IsEffectivelyVisible && handle.Grip.IsEffectivelyEnabled && handle.Header.IsEffectivelyVisible &&
        ReferenceEquals(handle.Header.DataContext, handle.Section) && ReferenceEquals(handle.Grip.DataContext, handle.Section) &&
        handle.Section.Name is not null && handle.Section.FoldKey is not null &&
        press.Scope.Sections.Any(section => ReferenceEquals(section, handle.Section));

    private bool OwnsRankPress(GroupRankPress press) =>
        MountedRankGrip(press, press.Source) && press.Owner.OwnsSidebarGroupRankScope(press.Scope);

    private GroupRankTarget? ReadTopRankTarget(GroupRankPress press, Border marker)
    {
        if (marker.Name != "SidebarActiveGroupTopRankTarget" || !marker.IsEffectivelyVisible ||
            !marker.IsEffectivelyEnabled || !this.IsVisualAncestorOf(marker) ||
            !ReferenceEquals(TopLevel.GetTopLevel(marker), press.Host) ||
            marker.GetVisualParent() is not StackPanel sectionPanel ||
            marker.DataContext is not SidebarActiveGroupSection { IsFirstUnpinnedSection: true } section ||
            !ReferenceEquals(sectionPanel.DataContext, section) ||
            !ReferenceEquals(press.Scope.Sections.FirstOrDefault(item => !item.Rows[0].Thread.IsPinned), section))
            return null;
        return new(marker, section, null, sectionPanel);
    }

    private GroupRankTarget? HitRankTarget(GroupRankPress press, Point point)
    {
        if (press.Host.InputHitTest(point) is not Visual hit || !this.IsVisualAncestorOf(hit)) return null;
        var ancestors = hit.GetVisualAncestors().Prepend(hit).ToArray();
        var marker = ancestors.OfType<Border>().FirstOrDefault(border => border.Name == "SidebarActiveGroupTopRankTarget");
        if (marker is not null)
            return ReferenceEquals(marker, press.TopMarker) && ReadTopRankTarget(press, marker) is { } top && !ReferenceEquals(top.Section, press.Source.Section)
                ? top : null;
        var header = ancestors.OfType<Grid>()
            .Where(grid => grid.Name == "SidebarActiveGroupRankHeader")
            .SelectMany(grid => grid.Children.OfType<Border>())
            .Where(grip => grip.Name == "SidebarActiveGroupRankGrip")
            .Select(ReadRankGrip)
            .FirstOrDefault(handle => handle is not null && MountedRankGrip(press, handle));
        return header is not null && !ReferenceEquals(header.Section, press.Source.Section)
            ? new(header.Grip, header.Section, header, header.Header) : null;
    }

    private bool MountedRankTarget(GroupRankPress press, GroupRankTarget target) =>
        target.Header is { } header ? MountedRankGrip(press, header)
            : ReferenceEquals(target.Paint, press.TopMarker) && ReadTopRankTarget(press, target.Paint) is { } top &&
                ReferenceEquals(top.Section, target.Section) && ReferenceEquals(top.Surface, target.Surface) &&
                !ReferenceEquals(top.Section, press.Source.Section);

    private void BeginSidebarGroupRankGrip(object? sender, PointerPressedEventArgs args)
    {
        if (args.Handled || args.Pointer.Type != PointerType.Mouse || args.KeyModifiers != KeyModifiers.None ||
            args.ClickCount != 1 || sender is not Border grip ||
            args.GetCurrentPoint(grip).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        CancelSidebarGroupRankGrip();
        if (Workspace is not { } owner || TopLevel.GetTopLevel(this) is not Window host ||
            ReadRankGrip(grip) is not { } source || owner.ReadSidebarGroupRankScope() is not { } scope ||
            host.InputHitTest(args.GetPosition(host)) is not Visual hit ||
            !(ReferenceEquals(hit, grip) || grip.IsVisualAncestorOf(hit))) return;
        var press = new GroupRankPress(host, owner, scope, source, args.Pointer, args.GetPosition(host));
        if (!OwnsRankPress(press)) return;
        _groupRankPress = press;
        owner.PropertyChanged += OnRankOwnerChanged;
        owner.Threads.CollectionChanged += OnRankCollectionChanged;
        owner.RecentThreads.CollectionChanged += OnRankCollectionChanged;
        owner.VisibleRecentThreads.CollectionChanged += OnRankCollectionChanged;
        scope.Project.PropertyChanged += OnRankOwnerChanged;
        host.Deactivated += OnRankHostDeactivated;
        host.AddHandler(KeyDownEvent, CancelRankOnEscape, RoutingStrategies.Tunnel, handledEventsToo: true);
        grip.DetachedFromVisualTree += OnRankGripDetached;
        args.Pointer.Capture(grip);
        if (!ReferenceEquals(args.Pointer.Captured, grip)) { CancelSidebarGroupRankGrip(); return; }
        // The actual captured grip must not open a popup across the fixed
        // drag hit plane. The scoped class restores the prior service/style
        // automatically; preserve the original tooltip binding and text.
        grip.Classes.Set("rankHeld", true);
        if (!ReferenceEquals(_groupRankPress, press)) return;
        ToolTip.SetIsOpen(grip, false);
        if (!ReferenceEquals(_groupRankPress, press)) return;
        args.Handled = true;
    }

    private void MoveSidebarGroupRankGrip(object? sender, PointerEventArgs args)
    {
        if (_groupRankPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        if (!OwnsRankPress(press) || !ReferenceEquals(args.Pointer.Captured, press.Source.Grip) ||
            !args.GetCurrentPoint(press.Source.Grip).Properties.IsLeftButtonPressed || args.KeyModifiers != KeyModifiers.None)
        {
            CancelSidebarGroupRankGrip();
            return;
        }
        var movement = args.GetPosition(press.Host) - press.Origin;
        if (press.Receipt is null && Math.Abs(movement.Y) >= 7 && Math.Abs(movement.Y) >= Math.Abs(movement.X))
        {
            var receipt = press.Owner.CaptureSidebarGroupRankDrag(press.Scope, press.Source.Section);
            if (receipt is null || !ReferenceEquals(_groupRankPress, press))
            {
                receipt?.Dispose();
                CancelSidebarGroupRankGrip();
                return;
            }
            press.Receipt = receipt;
            press.Source.Grip.Classes.Set("dragSource", true);
            // Keep layout stable: the marker has an existing fixed hit area,
            // only its paint changes after the exact gesture starts.
            var markers = this.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Name == "SidebarActiveGroupTopRankTarget")
                .Select(border => ReadTopRankTarget(press, border))
                .Where(top => top is not null && !ReferenceEquals(top.Section, press.Source.Section))
                .Take(2).ToArray();
            press.TopMarker = markers.Length == 1 ? markers[0]!.Paint : null;
            if (press.TopMarker is { } available)
            {
                available.Classes.Set("dragAvailable", true);
                if (!ReferenceEquals(_groupRankPress, press)) return;
                // Its passive tooltip can cover the neighboring ordinary
                // card's real hit surface during a held rank gesture.
                ToolTip.SetIsOpen(available, false);
                if (!ReferenceEquals(_groupRankPress, press)) return;
            }
        }
        if (press.Receipt is not null)
        {
            var target = HitRankTarget(press, args.GetPosition(press.Host));
            if (press.Target is not null) press.Target.Paint.Classes.Set("dragTarget", false);
            press.Target = target;
            if (target is not null) target.Paint.Classes.Set("dragTarget", true);
            RefreshGroupRankPaint(press, target);
        }
        args.Handled = true;
    }

    private void ReleaseSidebarGroupRankGrip(object? sender, PointerReleasedEventArgs args)
    {
        if (_groupRankPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        if (args.GetCurrentPoint(press.Source.Grip).Properties.IsLeftButtonPressed) return;
        var target = press.Receipt is not null && args.KeyModifiers == KeyModifiers.None &&
            ReferenceEquals(args.Pointer.Captured, press.Source.Grip) && OwnsRankPress(press)
            ? HitRankTarget(press, args.GetPosition(press.Host)) : null;
        var receipt = press.Receipt;
        press.Receipt = null;
        var preview = press.Target;
        CancelSidebarGroupRankGrip();
        args.Handled = true;
        if (receipt is null) return;
        using (receipt)
        {
            if (target is null || preview is null || !ReferenceEquals(target.Paint, preview.Paint) ||
                target.AtTop != preview.AtTop || !ReferenceEquals(target.Section, preview.Section) ||
                !ReferenceEquals(target.Surface, preview.Surface) ||
                !OwnsRankPress(press) || !MountedRankTarget(press, target)) return;
            press.Owner.CommitSidebarGroupRankDrag(press.Scope, receipt, press.Source.Section, target.Section, target.AtTop);
        }
    }

    private void LoseSidebarGroupRankGrip(object? sender, PointerCaptureLostEventArgs args)
    {
        if (_groupRankPress is { } press && ReferenceEquals(args.Pointer, press.Pointer) &&
            ReferenceEquals(sender, press.Source.Grip)) CancelSidebarGroupRankGrip();
    }

    private void OnRankOwnerChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_groupRankPress is { } press && (ReferenceEquals(sender, press.Scope.Project) ||
            args.PropertyName is nameof(MainWindowViewModel.SidebarActiveGroupSections) or
            nameof(MainWindowViewModel.ComposerDraftVisit) or nameof(MainWindowViewModel.ActiveThread) ||
            !OwnsRankPress(press))) CancelSidebarGroupRankGrip();
    }
    private void OnRankCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args) => CancelSidebarGroupRankGrip();
    private void OnRankHostDeactivated(object? sender, EventArgs args) => CancelSidebarGroupRankGrip();
    private void OnRankGripDetached(object? sender, VisualTreeAttachmentEventArgs args) => CancelSidebarGroupRankGrip();
    private void CancelRankOnEscape(object? sender, KeyEventArgs args)
    {
        if (_groupRankPress is null || args.Key != Key.Escape || args.KeyModifiers != KeyModifiers.None) return;
        CancelSidebarGroupRankGrip();
        args.Handled = true;
    }

    private void CancelSidebarGroupRankGrip()
    {
        if (_groupRankPress is not { } press) return;
        _groupRankPress = null;
        ClearGroupRankPaint();
        press.Owner.PropertyChanged -= OnRankOwnerChanged;
        press.Owner.Threads.CollectionChanged -= OnRankCollectionChanged;
        press.Owner.RecentThreads.CollectionChanged -= OnRankCollectionChanged;
        press.Owner.VisibleRecentThreads.CollectionChanged -= OnRankCollectionChanged;
        press.Scope.Project.PropertyChanged -= OnRankOwnerChanged;
        press.Host.Deactivated -= OnRankHostDeactivated;
        press.Host.RemoveHandler(KeyDownEvent, CancelRankOnEscape);
        press.Source.Grip.DetachedFromVisualTree -= OnRankGripDetached;
        press.Source.Grip.Classes.Set("dragSource", false);
        press.Source.Grip.Classes.Set("rankHeld", false);
        press.Target?.Paint.Classes.Set("dragTarget", false);
        press.TopMarker?.Classes.Set("dragAvailable", false);
        if (ReferenceEquals(press.Pointer.Captured, press.Source.Grip)) press.Pointer.Capture(null);
        press.Receipt?.Dispose();
    }
}
