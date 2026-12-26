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
    private sealed record GroupRankPress(Window Host, MainWindowViewModel Owner,
        MainWindowViewModel.SidebarGroupRankScope Scope, GroupRankGrip Source, IPointer Pointer, Point Origin)
    {
        internal SqliteOrchestrationEngine.SidebarGroupRankDrag? Receipt { get; set; }
        internal GroupRankGrip? Target { get; set; }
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

    private GroupRankGrip? HitRankTarget(GroupRankPress press, Point point)
    {
        if (press.Host.InputHitTest(point) is not Visual hit || !this.IsVisualAncestorOf(hit)) return null;
        return hit.GetVisualAncestors().Prepend(hit).OfType<Grid>()
            .Where(header => header.Name == "SidebarActiveGroupRankHeader")
            .SelectMany(header => header.Children.OfType<Border>())
            .Where(grip => grip.Name == "SidebarActiveGroupRankGrip")
            .Select(ReadRankGrip)
            .FirstOrDefault(handle => handle is not null && MountedRankGrip(press, handle));
    }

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
        }
        if (press.Receipt is not null)
        {
            var target = HitRankTarget(press, args.GetPosition(press.Host));
            if (ReferenceEquals(target?.Section, press.Source.Section)) target = null;
            if (press.Target is not null) press.Target.Grip.Classes.Set("dragTarget", false);
            press.Target = target;
            if (target is not null) target.Grip.Classes.Set("dragTarget", true);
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
            if (target is null || preview is null || !ReferenceEquals(target.Header, preview.Header) ||
                !ReferenceEquals(target.Section, preview.Section) || !OwnsRankPress(press) ||
                !MountedRankGrip(press, target)) return;
            press.Owner.CommitSidebarGroupRankDrag(press.Scope, receipt, press.Source.Section, target.Section);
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
        press.Owner.PropertyChanged -= OnRankOwnerChanged;
        press.Owner.Threads.CollectionChanged -= OnRankCollectionChanged;
        press.Owner.RecentThreads.CollectionChanged -= OnRankCollectionChanged;
        press.Owner.VisibleRecentThreads.CollectionChanged -= OnRankCollectionChanged;
        press.Scope.Project.PropertyChanged -= OnRankOwnerChanged;
        press.Host.Deactivated -= OnRankHostDeactivated;
        press.Host.RemoveHandler(KeyDownEvent, CancelRankOnEscape);
        press.Source.Grip.DetachedFromVisualTree -= OnRankGripDetached;
        press.Source.Grip.Classes.Set("dragSource", false);
        press.Target?.Grip.Classes.Set("dragTarget", false);
        if (ReferenceEquals(press.Pointer.Captured, press.Source.Grip)) press.Pointer.Capture(null);
        press.Receipt?.Dispose();
    }
}
