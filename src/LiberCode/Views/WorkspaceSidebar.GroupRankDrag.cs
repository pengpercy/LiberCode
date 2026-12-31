using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private sealed record GroupRankGrip(Grid Header, Border Grip, SidebarActiveGroupSection Section);
    private sealed record GroupRankTarget(Control Paint, SidebarActiveGroupSection Section, GroupRankGrip? Header, Visual Surface,
        SessionRowButton? Ordinary = null, Rect? OrdinaryBounds = null)
    {
        internal bool AtTop => Header is null && Ordinary is null;
    }
    private sealed record GroupRankPendingRelease(Point Position, GroupRankTarget Target,
        Rect SourceHeader, Rect SourceGrip, Rect TargetHeader, Rect TargetGrip);
    private sealed record GroupRankPress(Window Host, MainWindowViewModel Owner,
        MainWindowViewModel.SidebarGroupRankScope Scope, GroupRankGrip Source, IPointer Pointer, Point Origin, double? HeaderTop)
    {
        internal SqliteOrchestrationEngine.SidebarGroupRankDrag? Receipt { get; set; }
        internal GroupRankTarget? Target { get; set; }
        internal Border? TopMarker { get; set; }
        internal Visual[] OrdinaryVisibilityOwners { get; set; } = [];
        internal GroupRankPendingRelease? PendingRelease { get; set; }
        internal Point? LastAdmittedHeaderPosition { get; set; }
        internal Visual[] PendingVisualOwners { get; set; } = [];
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

    private GroupRankTarget? ReadAdjacentOrdinaryRankTarget(GroupRankPress press, SessionRowButton button)
    {
        // The existing full logical shelf witness remains authoritative. Admit
        // only its immediately preceding ordinary non-first section.
        var target = MainWindowViewModel.AdjacentOrdinaryRankTarget(press.Scope, press.Source.Section);
        if (target is null || !OwnsRankPress(press) ||
            _dragging is not null || _pinDropPreview is not null || _settledDropPreview is not null ||
            _activeSettledPreview is not null || press.HeaderTop is not { } headerTop ||
            press.Source.Header.TranslatePoint(default, press.Host) is not { } headerAt ||
            headerAt.Y != headerTop || !button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
            !button.IsArrangeValid || !button.Classes.Contains("threadRow") || button.PreviewHitPlane ||
            !ReferenceEquals(button.DataContext, target.Rows[0]) || !RecentThreadScroll.IsVisualAncestorOf(button) ||
            !ReferenceEquals(TopLevel.GetTopLevel(button), press.Host) ||
            button.FindAncestorOfType<ItemsControl>() is not { } rows ||
            rows.GetVisualParent() is not StackPanel panel || !ReferenceEquals(panel.DataContext, target) ||
            !rows.Items.Cast<object>().SequenceEqual(target.Rows.Cast<object>(), ReferenceEqualityComparer.Instance) ||
            panel.FindAncestorOfType<ItemsControl>() is not { } outer ||
            press.Source.Header.GetVisualParent() is not StackPanel groupPanel ||
            !ReferenceEquals(groupPanel.DataContext, press.Source.Section) ||
            !ReferenceEquals(groupPanel.FindAncestorOfType<ItemsControl>(), outer) ||
            !outer.Items.Cast<object>().SequenceEqual(press.Scope.Sections.Cast<object>(), ReferenceEqualityComparer.Instance) ||
            !ReferenceEquals(FindExactGroupRow(panel, target.Rows[0]), button) ||
            button.TranslatePoint(default, press.Host) is not { } at ||
            button.Bounds.Width <= 0 || button.Bounds.Height is <= 0 or > 128 ||
            !double.IsFinite(at.X) || !double.IsFinite(at.Y)) return null;
        return new(button, target, null, panel, button, new Rect(at, button.Bounds.Size));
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
        if (header is not null && !ReferenceEquals(header.Section, press.Source.Section))
            return new(header.Grip, header.Section, header, header.Header);
        // Dragging the heading upwards crosses the preceding row with its
        // leading edge, not with the centre of the expanded group.
        if (ancestors.OfType<SessionRowButton>().FirstOrDefault() is not { } ordinary ||
            ReadAdjacentOrdinaryRankTarget(press, ordinary) is not { OrdinaryBounds: { } bounds } adjacent ||
            press.HeaderTop is not { } topY) return null;
        var offset = press.Origin.Y - topY;
        return offset >= 0 && offset <= press.Source.Header.Bounds.Height && bounds.Contains(point) &&
            point.Y - offset <= bounds.Center.Y ? adjacent : null;
    }

    private bool MountedRankTarget(GroupRankPress press, GroupRankTarget target) =>
        target.Header is { } header ? MountedRankGrip(press, header)
            : target.Ordinary is { } ordinary ? ReadAdjacentOrdinaryRankTarget(press, ordinary) is { } current &&
                SameRankTarget(current, target)
            : target.Paint is Border marker && ReferenceEquals(marker, press.TopMarker) && ReadTopRankTarget(press, marker) is { } top &&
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
        var press = new GroupRankPress(host, owner, scope, source, args.Pointer, args.GetPosition(host),
            source.Header.TranslatePoint(default, host)?.Y);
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
            args.KeyModifiers != KeyModifiers.None || press.PendingRelease is not null)
        {
            CancelSidebarGroupRankGrip();
            return;
        }
        var properties = args.GetCurrentPoint(press.Source.Grip).Properties;
        if (!properties.IsLeftButtonPressed)
        {
            // A native final move can already report the released button.
            // Keep only an already-previewed named-header receipt, never
            // commit on this movement and never admit a fresh drop target.
            if (TryRetainRankForPhysicalRelease(press, args, properties)) args.Handled = true;
            else CancelSidebarGroupRankGrip();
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
            press.TopMarker = markers.Length == 1 && markers[0]!.Paint is Border exactMarker ? exactMarker : null;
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
            SetRankTarget(press, target);
            if (!ReferenceEquals(_groupRankPress, press)) return;
            RefreshGroupRankPaint(press, press.Target);
            if (!ReferenceEquals(_groupRankPress, press)) return;
            press.LastAdmittedHeaderPosition = press.Target?.Header is not null &&
                args.Pointer.Type == PointerType.Mouse && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed &&
                !properties.IsXButton1Pressed && !properties.IsXButton2Pressed ? args.GetPosition(press.Host) : null;
        }
        args.Handled = true;
    }

    private static bool NoRankMouseButtons(PointerPointProperties properties) =>
        !properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed &&
        !properties.IsXButton1Pressed && !properties.IsXButton2Pressed;

    private static Rect? RankHostBounds(Visual visual, Window host)
    {
        if (visual.TranslatePoint(default, host) is not { } at ||
            !double.IsFinite(at.X) || !double.IsFinite(at.Y) ||
            !double.IsFinite(visual.Bounds.Width) || !double.IsFinite(visual.Bounds.Height) ||
            visual.Bounds.Width <= 0 || visual.Bounds.Height <= 0) return null;
        return new Rect(at, visual.Bounds.Size);
    }

    private bool MatchesPendingRankVisuals(GroupRankPress press, GroupRankPendingRelease pending)
    {
        return pending.Target.Header is { } header &&
            OwnsRankPress(press) && MountedRankTarget(press, pending.Target) &&
            RankHostBounds(press.Source.Header, press.Host) == pending.SourceHeader &&
            RankHostBounds(press.Source.Grip, press.Host) == pending.SourceGrip &&
            RankHostBounds(header.Header, press.Host) == pending.TargetHeader &&
            RankHostBounds(header.Grip, press.Host) == pending.TargetGrip &&
            HitRankTarget(press, pending.Position) is { } current && SameRankTarget(current, pending.Target);
    }

    private bool TryRetainRankForPhysicalRelease(GroupRankPress press, PointerEventArgs args, PointerPointProperties properties)
    {
        var position = args.GetPosition(press.Host);
        if (args.Pointer.Type != PointerType.Mouse || !NoRankMouseButtons(properties) ||
            !double.IsFinite(position.X) || !double.IsFinite(position.Y) ||
            press.Receipt is null || press.Target is not { Header: { } header } target ||
            press.LastAdmittedHeaderPosition is not { } prior || prior == position ||
            RankHostBounds(press.Source.Header, press.Host) is not { } sourceHeader ||
            RankHostBounds(press.Source.Grip, press.Host) is not { } sourceGrip ||
            RankHostBounds(header.Header, press.Host) is not { } targetHeader ||
            RankHostBounds(header.Grip, press.Host) is not { } targetGrip) return false;
        var pending = new GroupRankPendingRelease(position, target, sourceHeader, sourceGrip, targetHeader, targetGrip);
        if (!MatchesPendingRankVisuals(press, pending)) return false;
        press.PendingRelease = pending;

        // These handlers only retire the existing capability. They never
        // capture another pointer, consume another gesture or commit.
        press.Host.AddHandler(PointerPressedEvent, CancelPendingRankOnPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        press.Host.AddHandler(PointerMovedEvent, CancelPendingRankOnMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        press.Host.AddHandler(PointerReleasedEvent, RetirePendingRankOnOtherRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        press.Host.AddHandler(KeyUpEvent, CancelPendingRankOnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        press.Host.LayoutUpdated += OnPendingRankLayoutUpdated;
        press.PendingVisualOwners = press.Source.Grip.GetSelfAndVisualAncestors()
            .Concat(header.Grip.GetSelfAndVisualAncestors()).Distinct<Visual>(ReferenceEqualityComparer.Instance).ToArray();
        foreach (var visual in press.PendingVisualOwners)
        {
            visual.DetachedFromVisualTree += OnPendingRankVisualDetached;
            visual.DataContextChanged += OnPendingRankVisualContextChanged;
            visual.PropertyChanged += OnPendingRankVisualChanged;
        }
        return ReferenceEquals(_groupRankPress, press);
    }

    private bool MatchesPendingRankRelease(GroupRankPress press, GroupRankPendingRelease pending, PointerReleasedEventArgs args)
    {
        var properties = args.GetCurrentPoint(press.Source.Grip).Properties;
        return ReferenceEquals(args.Pointer, press.Pointer) && args.Pointer.Type == PointerType.Mouse &&
            ReferenceEquals(args.Pointer.Captured, press.Source.Grip) && args.KeyModifiers == KeyModifiers.None &&
            args.InitialPressMouseButton == MouseButton.Left && properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased &&
            NoRankMouseButtons(properties) && args.GetPosition(press.Host) == pending.Position &&
            ReferenceEquals(press.Target, pending.Target) && MatchesPendingRankVisuals(press, pending);
    }

    private void CancelPendingRankOnPress(object? sender, PointerPressedEventArgs args)
    {
        if (_groupRankPress?.PendingRelease is not null) CancelSidebarGroupRankGrip();
    }
    private void CancelPendingRankOnMove(object? sender, PointerEventArgs args)
    {
        if (_groupRankPress?.PendingRelease is not null) CancelSidebarGroupRankGrip();
    }
    private void RetirePendingRankOnOtherRelease(object? sender, PointerReleasedEventArgs args)
    {
        if (_groupRankPress is { PendingRelease: { } pending } press && !MatchesPendingRankRelease(press, pending, args))
            CancelSidebarGroupRankGrip();
    }
    private void CancelPendingRankOnKeyUp(object? sender, KeyEventArgs args)
    {
        if (_groupRankPress?.PendingRelease is not null) CancelSidebarGroupRankGrip();
    }
    private void OnPendingRankLayoutUpdated(object? sender, EventArgs args)
    {
        if (_groupRankPress is { PendingRelease: { } pending } press && !MatchesPendingRankVisuals(press, pending))
            CancelSidebarGroupRankGrip();
    }
    private void RetirePendingRankVisualOwner(object? sender)
    {
        if (_groupRankPress is { PendingRelease: not null } press &&
            press.PendingVisualOwners.Any(visual => ReferenceEquals(visual, sender))) CancelSidebarGroupRankGrip();
    }
    private void OnPendingRankVisualDetached(object? sender, VisualTreeAttachmentEventArgs args) => RetirePendingRankVisualOwner(sender);
    private void OnPendingRankVisualContextChanged(object? sender, EventArgs args) => RetirePendingRankVisualOwner(sender);
    private void OnPendingRankVisualChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Visual.IsVisibleProperty || args.Property == IsEffectivelyEnabledProperty)
            RetirePendingRankVisualOwner(sender);
    }

    private void ClearPendingRankRelease(GroupRankPress press)
    {
        if (press.PendingRelease is null) return;
        press.PendingRelease = null;
        press.Host.RemoveHandler(PointerPressedEvent, CancelPendingRankOnPress);
        press.Host.RemoveHandler(PointerMovedEvent, CancelPendingRankOnMove);
        press.Host.RemoveHandler(PointerReleasedEvent, RetirePendingRankOnOtherRelease);
        press.Host.RemoveHandler(KeyUpEvent, CancelPendingRankOnKeyUp);
        press.Host.LayoutUpdated -= OnPendingRankLayoutUpdated;
        foreach (var visual in press.PendingVisualOwners)
        {
            visual.DetachedFromVisualTree -= OnPendingRankVisualDetached;
            visual.DataContextChanged -= OnPendingRankVisualContextChanged;
            visual.PropertyChanged -= OnPendingRankVisualChanged;
        }
        press.PendingVisualOwners = [];
    }

    private static bool SameRankTarget(GroupRankTarget first, GroupRankTarget second) =>
        ReferenceEquals(first.Paint, second.Paint) && ReferenceEquals(first.Section, second.Section) &&
        ReferenceEquals(first.Surface, second.Surface) && first.AtTop == second.AtTop &&
        ReferenceEquals(first.Ordinary, second.Ordinary) && first.OrdinaryBounds == second.OrdinaryBounds;

    private void SetRankTarget(GroupRankPress press, GroupRankTarget? target)
    {
        if (press.Target is { } old && target is not null && SameRankTarget(old, target)) return;
        ClearRankTarget(press);
        if (target is null || !ReferenceEquals(_groupRankPress, press)) return;
        press.Target = target;
        if (target.Ordinary is { } ordinary)
        {
            // A newly detached/remounted or hidden target cannot authorize
            // a release even when its logical ThreadRow happens to be reused.
            ordinary.DetachedFromVisualTree += OnAdjacentOrdinaryDetached;
            ordinary.DataContextChanged += OnAdjacentOrdinaryContextChanged;
            press.OrdinaryVisibilityOwners = ordinary.GetSelfAndVisualAncestors()
                .Concat(press.Source.Grip.GetSelfAndVisualAncestors())
                .Distinct<Visual>(ReferenceEqualityComparer.Instance).ToArray();
            foreach (var visual in press.OrdinaryVisibilityOwners)
                visual.PropertyChanged += OnAdjacentOrdinaryVisibilityChanged;
        }
        target.Paint.Classes.Set("dragTarget", true);
        if (!ReferenceEquals(_groupRankPress, press)) return;
        if (target.Ordinary is not null)
        {
            // Keep the already-owned physical row's tooltip from covering
            // the hit surface while a real held grip occupies this slot.
            ToolTip.SetIsOpen(target.Paint, false);
            if (!ReferenceEquals(_groupRankPress, press)) return;
            if (ToolTip.GetServiceEnabled(target.Paint) || !MountedRankTarget(press, target))
                CancelSidebarGroupRankGrip();
            else RecentThreadScroll.LayoutUpdated += OnAdjacentOrdinaryLayoutUpdated;
        }
    }

    private void ClearRankTarget(GroupRankPress press)
    {
        var previous = press.Target;
        press.Target = null;
        if (previous?.Ordinary is { } ordinary)
        {
            RecentThreadScroll.LayoutUpdated -= OnAdjacentOrdinaryLayoutUpdated;
            ordinary.DetachedFromVisualTree -= OnAdjacentOrdinaryDetached;
            ordinary.DataContextChanged -= OnAdjacentOrdinaryContextChanged;
            foreach (var visual in press.OrdinaryVisibilityOwners)
                visual.PropertyChanged -= OnAdjacentOrdinaryVisibilityChanged;
        }
        press.OrdinaryVisibilityOwners = [];
        previous?.Paint.Classes.Set("dragTarget", false);
    }

    private void OnAdjacentOrdinaryLayoutUpdated(object? sender, EventArgs args)
    {
        if (_groupRankPress is { Target: { Ordinary: not null } target } press && !MountedRankTarget(press, target))
            CancelSidebarGroupRankGrip();
    }

    private void OnAdjacentOrdinaryDetached(object? sender, VisualTreeAttachmentEventArgs args) => CancelSidebarGroupRankGrip();
    private void OnAdjacentOrdinaryContextChanged(object? sender, EventArgs args) => CancelSidebarGroupRankGrip();
    private void OnAdjacentOrdinaryVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Visual.IsVisibleProperty || args.Property == IsEffectivelyEnabledProperty)
            CancelSidebarGroupRankGrip();
    }

    private void ReleaseSidebarGroupRankGrip(object? sender, PointerReleasedEventArgs args)
    {
        if (_groupRankPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        var pending = press.PendingRelease;
        if (pending is not null && !MatchesPendingRankRelease(press, pending, args))
        {
            CancelSidebarGroupRankGrip();
            return;
        }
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
            if (target is null || preview is null || !SameRankTarget(target, preview) ||
                !OwnsRankPress(press) || !MountedRankTarget(press, target) ||
                (pending is not null && !MatchesPendingRankVisuals(press, pending))) return;
            press.Owner.CommitSidebarGroupRankDrag(press.Scope, receipt, press.Source.Section, target.Section, target.AtTop,
                beforeAdjacentOrdinary: target.Ordinary is not null);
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
        if (_groupRankPress is not { } press) return;
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
        {
            CancelSidebarGroupRankGrip();
            args.Handled = true;
        }
        else if (press.PendingRelease is not null)
            CancelSidebarGroupRankGrip(); // Competing key input remains ordinary, unconsumed input.
    }

    private void CancelSidebarGroupRankGrip()
    {
        if (_groupRankPress is not { } press) return;
        _groupRankPress = null;
        ClearPendingRankRelease(press);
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
        ClearRankTarget(press);
        press.TopMarker?.Classes.Set("dragAvailable", false);
        if (ReferenceEquals(press.Pointer.Captured, press.Source.Grip)) press.Pointer.Capture(null);
        press.Receipt?.Dispose();
    }
}
