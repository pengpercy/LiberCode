using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    // A paint-only subset of group-rank preview. Never changes the existing
    // pointer capture, accepted targets, layout, or rank transaction.
    private sealed class GroupRankPaintCell(Button button, object context, ContentPresenter paint, double shift)
    {
        public Button Button { get; } = button;
        public object Context { get; } = context;
        public ContentPresenter Paint { get; } = paint;
        public TranslateTransform Transform { get; } = new(0, shift);
        public bool HitPlaneApplied { get; set; }
        public bool PaintClassApplied { get; set; }
        public bool TransformApplied { get; set; }
    }

    private sealed record GroupRankPaint(GroupRankPress Press, GroupRankTarget Target, StackPanel GroupPanel,
        SessionRowButton Ordinary, Grid Header, SessionRowButton[] Members, double OrdinaryPitch, double GroupPitch,
        GroupRankPaintCell[] Cells, Visual[] VisibilityOwners);
    private GroupRankPaint? _groupRankPaint;

    private void RefreshGroupRankPaint(GroupRankPress press, GroupRankTarget? target)
    {
        if (target is not null && _groupRankPaint is { } previous &&
            ReferenceEquals(previous.Press, press) && ReferenceEquals(previous.Target.Paint, target.Paint) &&
            ReferenceEquals(previous.Target.Section, target.Section) && ReferenceEquals(previous.Target.Surface, target.Surface) &&
            OwnsGroupRankPaint(previous)) return;
        ClearGroupRankPaint();

        // Exact first ordinary row immediately followed by a complete expanded
        // two-member group. Existing native rank admission and top-marker hit
        // semantics remain the sole authority; other drags retain old paint.
        if (!ReferenceEquals(_groupRankPress, press) || press.Receipt is null || target is not { AtTop: true } ||
            !OwnsRankPress(press) || !MountedRankTarget(press, target) ||
            ToolTip.GetServiceEnabled(press.Source.Grip) || ToolTip.GetServiceEnabled(target.Paint) ||
            ToolTip.GetIsOpen(press.Source.Grip) || ToolTip.GetIsOpen(target.Paint) || _pinDropPreview is not null ||
            _settledDropPreview is not null || _activeSettledPreview is not null || press.Source.Section.IsCollapsed || press.Source.Section.Rows.Count != 2 ||
            target.Section.Name is not null || target.Section.FoldKey is not null || target.Section.Rows.Count != 1 ||
            target.Section.Rows[0].Thread.IsPinned || target.Surface is not StackPanel ordinaryPanel ||
            press.Source.Header.GetVisualParent() is not StackPanel groupPanel ||
            !ReferenceEquals(groupPanel.DataContext, press.Source.Section)) return;
        var first = Array.FindIndex(press.Scope.Sections, section => ReferenceEquals(section, target.Section));
        if (first < 0 || first + 1 >= press.Scope.Sections.Length ||
            !ReferenceEquals(press.Scope.Sections[first + 1], press.Source.Section)) return;

        var ordinary = FindExactGroupRow(ordinaryPanel, target.Section.Rows[0]);
        var members = press.Source.Section.Rows.Select(row => FindExactGroupRow(groupPanel, row)).ToArray();
        var disclosures = press.Source.Header.Children.OfType<ToggleButton>().Where(button =>
            button.Name == "SidebarActiveGroupDisclosure" && button.IsEffectivelyVisible &&
            ReferenceEquals(button.DataContext, press.Source.Section)).Take(2).ToArray();
        if (ordinary is null || members.Any(row => row is null) || disclosures.Length != 1) return;
        var mountedMembers = members.OfType<SessionRowButton>().ToArray();
        if (!OwnsExactGroupRankPanels(press, target, ordinaryPanel, groupPanel, ordinary, mountedMembers) ||
            !MeasureGroupRankPaint(groupPanel, ordinary, press.Source.Header, mountedMembers, out var ordinaryPitch, out var groupPitch)) return;

        // All actual interactive controls stay in their original positions.
        // The source grip stays captured; only disclosure/card content moves.
        var desired = new (Button Button, object Context, double Shift)[]
        {
            (ordinary, target.Section.Rows[0], groupPitch),
            (disclosures[0], press.Source.Section, -ordinaryPitch),
            (mountedMembers[0], press.Source.Section.Rows[0], -ordinaryPitch),
            (mountedMembers[1], press.Source.Section.Rows[1], -ordinaryPitch)
        };
        List<GroupRankPaintCell> cells = [];
        foreach (var (button, context, shift) in desired)
        {
            if (FindPaint(button) is not { RenderTransform: null } paint || !paint.IsArrangeValid ||
                button is SessionRowButton { PreviewHitPlane: true } || button.Classes.Contains("groupRankShift") ||
                button is not SessionRowButton && paint.IsHitTestVisible || !ReferenceEquals(button.DataContext, context)) return;
            cells.Add(new(button, context, paint, shift));
        }
        var visibility = cells.SelectMany(cell => cell.Button.GetSelfAndVisualAncestors())
            .Concat(press.Source.Grip.GetSelfAndVisualAncestors())
            .Concat(target.Paint.GetSelfAndVisualAncestors()).Distinct<Visual>(ReferenceEqualityComparer.Instance).ToArray();
        var preview = new GroupRankPaint(press, target, groupPanel, ordinary, press.Source.Header, mountedMembers,
            ordinaryPitch, groupPitch, cells.ToArray(), visibility);
        _groupRankPaint = preview;
        RecentThreadScroll.LayoutUpdated += GroupRankPaintLayoutUpdated;
        groupPanel.DataContextChanged += GroupRankPaintContextChanged;
        ordinaryPanel.DataContextChanged += GroupRankPaintContextChanged;
        foreach (var visual in visibility) visual.PropertyChanged += GroupRankPaintVisibilityChanged;
        foreach (var cell in cells)
        {
            cell.Button.DetachedFromVisualTree += GroupRankPaintDetached;
            cell.Paint.DetachedFromVisualTree += GroupRankPaintDetached;
            cell.Button.DataContextChanged += GroupRankPaintContextChanged;
        }
        // Set ownership flags before notifications; cancellation can occur
        // synchronously during any visual property setter.
        foreach (var cell in cells)
        {
            if (!ReferenceEquals(_groupRankPaint, preview)) return;
            if (cell.Button is SessionRowButton row)
            {
                cell.HitPlaneApplied = true;
                row.PreviewHitPlane = true;
                if (!ReferenceEquals(_groupRankPaint, preview)) return;
                cell.PaintClassApplied = true;
                row.Classes.Add("groupRankShift");
            }
            if (!ReferenceEquals(_groupRankPaint, preview)) return;
            cell.TransformApplied = true;
            cell.Paint.SetCurrentValue(Visual.RenderTransformProperty, cell.Transform);
        }
        if (ReferenceEquals(_groupRankPaint, preview) && !OwnsGroupRankPaint(preview)) ClearGroupRankPaint();
    }

    private static SessionRowButton? FindExactGroupRow(StackPanel panel, ThreadRow row)
    {
        var matches = panel.GetVisualDescendants().OfType<SessionRowButton>().Where(button =>
            button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.IsArrangeValid &&
            button.Classes.Contains("threadRow") && ReferenceEquals(button.DataContext, row)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static bool OwnsExactGroupRankPanels(GroupRankPress press, GroupRankTarget target, StackPanel ordinaryPanel, StackPanel groupPanel,
        SessionRowButton ordinary, SessionRowButton[] members)
    {
        // The complete measured block is not a collection of individually
        // matching rows from different item panels. Both section containers
        // belong to one mounted shelf, and each inner items control supplies
        // exactly its declared rows, in the same visual order.
        if (members.Length != 2 || ordinaryPanel.FindAncestorOfType<ItemsControl>() is not { } outer ||
            !ReferenceEquals(groupPanel.FindAncestorOfType<ItemsControl>(), outer) ||
            !outer.IsEffectivelyVisible ||
            !outer.Items.Cast<object>().SequenceEqual(press.Scope.Sections.Cast<object>(), ReferenceEqualityComparer.Instance) ||
            ordinary.FindAncestorOfType<ItemsControl>() is not { } ordinaryItems ||
            members[0].FindAncestorOfType<ItemsControl>() is not { } memberItems ||
            !ReferenceEquals(members[1].FindAncestorOfType<ItemsControl>(), memberItems) ||
            !ReferenceEquals(ordinaryItems.GetVisualParent(), ordinaryPanel) ||
            !ReferenceEquals(memberItems.GetVisualParent(), groupPanel) ||
            !ordinaryItems.Items.Cast<object>().SequenceEqual(target.Section.Rows.Cast<object>(), ReferenceEqualityComparer.Instance) ||
            !memberItems.Items.Cast<object>().SequenceEqual(press.Source.Section.Rows.Cast<object>(), ReferenceEqualityComparer.Instance))
            return false;
        return ExactRows(ordinaryPanel, [ordinary]) && ExactRows(groupPanel, members);

        static bool ExactRows(StackPanel panel, SessionRowButton[] expected) =>
            panel.GetVisualDescendants().OfType<SessionRowButton>()
                .Where(row => row.IsEffectivelyVisible && row.Classes.Contains("threadRow"))
                .Take(expected.Length + 1).SequenceEqual(expected, ReferenceEqualityComparer.Instance);
    }

    private bool MeasureGroupRankPaint(StackPanel group, SessionRowButton ordinary, Grid header, SessionRowButton[] members,
        out double ordinaryPitch, out double groupPitch)
    {
        ordinaryPitch = groupPitch = 0;
        if (members.Length != 2 || !group.IsArrangeValid || !header.IsArrangeValid ||
            !ordinary.IsArrangeValid || members.Any(row => !row.IsArrangeValid) ||
            group.TranslatePoint(default, RecentThreadScroll) is not { } g ||
            ordinary.TranslatePoint(default, RecentThreadScroll) is not { } a ||
            header.TranslatePoint(default, RecentThreadScroll) is not { } heading ||
            members[0].TranslatePoint(default, RecentThreadScroll) is not { } first ||
            members[1].TranslatePoint(default, RecentThreadScroll) is not { } second) return false;
        ordinaryPitch = g.Y - a.Y;
        groupPitch = group.Bounds.Height;
        return double.IsFinite(ordinaryPitch) && double.IsFinite(groupPitch) &&
            ordinary.Bounds.Width > 0 && Math.Abs(first.X - a.X) < .5 && Math.Abs(second.X - a.X) < .5 &&
            Math.Abs(members[0].Bounds.Width - ordinary.Bounds.Width) < .5 &&
            Math.Abs(members[1].Bounds.Width - ordinary.Bounds.Width) < .5 &&
            ordinary.Bounds.Height is > 0 and <= 128 && ordinaryPitch >= ordinary.Bounds.Height &&
            ordinaryPitch <= ordinary.Bounds.Height + 16 &&
            header.Bounds.Height > 0 && Math.Abs(heading.Y - g.Y) < 1 &&
            first.Y >= heading.Y + header.Bounds.Height && first.Y <= heading.Y + header.Bounds.Height + 16 &&
            members[0].Bounds.Height is > 0 and <= 128 && members[1].Bounds.Height is > 0 and <= 128 &&
            second.Y - first.Y >= members[0].Bounds.Height && second.Y - first.Y <= members[0].Bounds.Height + 16 &&
            groupPitch >= second.Y - g.Y + members[1].Bounds.Height &&
            groupPitch <= second.Y - g.Y + members[1].Bounds.Height + 16 && groupPitch <= 384;
    }

    private bool OwnsGroupRankPaint(GroupRankPaint preview) =>
        ReferenceEquals(_groupRankPaint, preview) && ReferenceEquals(_groupRankPress, preview.Press) &&
        preview.Press.Receipt is not null && preview.Press.Target is { } current &&
        ReferenceEquals(current.Paint, preview.Target.Paint) && ReferenceEquals(current.Section, preview.Target.Section) &&
        ReferenceEquals(current.Surface, preview.Target.Surface) &&
        !ToolTip.GetServiceEnabled(preview.Press.Source.Grip) && !ToolTip.GetServiceEnabled(preview.Target.Paint) &&
        !ToolTip.GetIsOpen(preview.Press.Source.Grip) && !ToolTip.GetIsOpen(preview.Target.Paint) &&
        _pinDropPreview is null &&
        _settledDropPreview is null && _activeSettledPreview is null &&
        MountedRankGrip(preview.Press, preview.Press.Source) && MountedRankTarget(preview.Press, preview.Target) &&
        ReferenceEquals(preview.GroupPanel.DataContext, preview.Press.Source.Section) &&
        ReferenceEquals(preview.Header.GetVisualParent(), preview.GroupPanel) &&
        preview.Target.Surface.IsVisualAncestorOf(preview.Ordinary) &&
        preview.Members.All(member => preview.GroupPanel.IsVisualAncestorOf(member)) &&
        preview.Target.Surface is StackPanel ordinaryPanel &&
        OwnsExactGroupRankPanels(preview.Press, preview.Target, ordinaryPanel, preview.GroupPanel, preview.Ordinary, preview.Members) &&
        MeasureGroupRankPaint(preview.GroupPanel, preview.Ordinary, preview.Header, preview.Members, out var ordinary, out var group) &&
        ordinary == preview.OrdinaryPitch && group == preview.GroupPitch &&
        preview.Cells.All(cell => cell.Button.IsEffectivelyVisible && cell.Button.IsEffectivelyEnabled &&
            RecentThreadScroll.IsVisualAncestorOf(cell.Button) && ReferenceEquals(cell.Button.DataContext, cell.Context) &&
            ReferenceEquals(FindPaint(cell.Button), cell.Paint) && ReferenceEquals(cell.Paint.RenderTransform, cell.Transform) &&
            (cell.Button is not SessionRowButton row || row.PreviewHitPlane && row.Classes.Contains("groupRankShift")));

    private void GroupRankPaintLayoutUpdated(object? sender, EventArgs args)
    {
        // If the actual hit-plane measurement changes without pointer motion,
        // retire this paint instead of moving a stale slot. The next pointer
        // move may recapture the exact current geometry through the same gate.
        if (_groupRankPaint is { } preview && !OwnsGroupRankPaint(preview)) ClearGroupRankPaint();
    }

    private void GroupRankPaintVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Visual.IsVisibleProperty || args.Property == IsEffectivelyEnabledProperty) ClearGroupRankPaint();
    }
    private void GroupRankPaintDetached(object? sender, VisualTreeAttachmentEventArgs args) => ClearGroupRankPaint();
    private void GroupRankPaintContextChanged(object? sender, EventArgs args) => ClearGroupRankPaint();

    private void ClearGroupRankPaint()
    {
        if (_groupRankPaint is not { } preview) return;
        _groupRankPaint = null;
        RecentThreadScroll.LayoutUpdated -= GroupRankPaintLayoutUpdated;
        preview.GroupPanel.DataContextChanged -= GroupRankPaintContextChanged;
        if (preview.Target.Surface is StackPanel ordinaryPanel)
            ordinaryPanel.DataContextChanged -= GroupRankPaintContextChanged;
        foreach (var visual in preview.VisibilityOwners) visual.PropertyChanged -= GroupRankPaintVisibilityChanged;
        foreach (var cell in preview.Cells)
        {
            cell.Button.DetachedFromVisualTree -= GroupRankPaintDetached;
            cell.Paint.DetachedFromVisualTree -= GroupRankPaintDetached;
            cell.Button.DataContextChanged -= GroupRankPaintContextChanged;
            var stillOwned = cell.Paint.RenderTransform is null || ReferenceEquals(cell.Paint.RenderTransform, cell.Transform);
            if (cell.TransformApplied && ReferenceEquals(cell.Paint.RenderTransform, cell.Transform))
                cell.Paint.SetCurrentValue(Visual.RenderTransformProperty, null);
            if (cell.PaintClassApplied) cell.Button.Classes.Remove("groupRankShift");
            if (stillOwned && cell.HitPlaneApplied && cell.Paint.RenderTransform is null &&
                cell.Button is SessionRowButton row) row.PreviewHitPlane = false;
        }
    }
}
