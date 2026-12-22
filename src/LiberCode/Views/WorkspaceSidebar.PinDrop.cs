using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private sealed record PinCardPaint(SessionRowButton Button, ThreadRow Row, ContentPresenter Content);
    private sealed record ShiftedPinCard(PinCardPaint Paint, TranslateTransform Transform);
    private sealed class PinDropPreview(PinCardPaint source, PinCardPaint next, PinCardPaint targetPaint,
        MainWindowViewModel.PinDragPlacement placement, double vacancy, ThreadRow[] visible, IReadOnlyList<ShiftedPinCard> shifted)
    {
        public PinCardPaint Source { get; } = source;
        public PinCardPaint Next { get; } = next;
        public PinCardPaint TargetPaint { get; } = targetPaint;
        public SessionRowButton Target => TargetPaint.Button;
        public MainWindowViewModel.PinDragPlacement Placement { get; set; } = placement;
        public double Vacancy { get; } = vacancy;
        public ThreadRow[] Visible { get; set; } = visible;
        public IReadOnlyList<ShiftedPinCard> Shifted { get; } = shifted;
    }
    private MainWindowViewModel.PinDragOrigin? _pinDragOrigin;
    private PinDropPreview? _pinDropPreview;
    private bool _pinDropLayoutDirty;

    private bool TryShowPinDropPreview(Button dropButton, ThreadRow target, ThreadRecord source, bool after)
    {
        if (dropButton is not SessionRowButton targetButton || Workspace is not { } owner || _pinDragOrigin is not { } origin ||
            !ReferenceEquals(origin.Source.Thread, source) || !RecentThreadScroll.IsVisualAncestorOf(targetButton) ||
            owner.PlanPinToActive(origin, target, after) is not { } placement)
        {
            ClearPinDropPreview();
            return false;
        }
        // Avoid sorting all mounted cards for repeated pointer events in the
        // same arranged layout. Keep the model/placement checks above.
        if (!_pinDropLayoutDirty && RecentThreadScroll.IsArrangeValid &&
            _pinDropPreview is { } cached && SamePinSlot(cached) &&
            owner.VisibleRecentThreads.SequenceEqual(cached.Visible, ReferenceEqualityComparer.Instance) &&
            StillMounted(cached.Source) && StillMounted(cached.Next) && StillMounted(cached.TargetPaint) &&
            cached.Source.Button.TranslatePoint(default, RecentThreadScroll) is { } from &&
            cached.Next.Button.TranslatePoint(default, RecentThreadScroll) is { } next &&
            next.Y - from.Y == cached.Vacancy && cached.Shifted.All(item => StillMounted(item.Paint) &&
                ReferenceEquals(item.Paint.Content.RenderTransform, item.Transform)))
        {
            // Paint may be reused, but Drop consumes the latest validated plan.
            cached.Placement = placement;
            return true;
        }

        // Measure the mounted hit plane, never the offset paint. Even the
        // same insertion slot can move when a card is remeasured mid-drag.
        var visibleRows = owner.VisibleRecentThreads.ToArray();
        var visible = new HashSet<ThreadRow>(visibleRows, ReferenceEqualityComparer.Instance);
        var rows = RecentThreadScroll.GetVisualDescendants().OfType<SessionRowButton>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && visible.Contains(row))
            .Select(button => (Button: button, Row: (ThreadRow)button.DataContext!,
                Y: button.TranslatePoint(default, RecentThreadScroll)?.Y))
            .Where(row => row.Y is not null).OrderBy(row => row.Y).ToArray();
        var start = Array.FindIndex(rows, item => ReferenceEquals(item.Row, origin.Source));
        var end = Array.FindIndex(rows, item => ReferenceEquals(item.Button, targetButton) && ReferenceEquals(item.Row, target));
        if (start < 0 || end <= start || rows.Skip(start).Take(end - start + 1)
            .Any(item => item.Row.Thread.ProjectId != source.ProjectId)) return RejectPreview();
        var sourceButton = rows[start].Button;
        var vacancy = rows[start + 1].Y!.Value - rows[start].Y!.Value;
        if (!double.IsFinite(vacancy) || vacancy < sourceButton.Bounds.Height || vacancy > sourceButton.Bounds.Height + 16 ||
            FindPaint(sourceButton) is not { } sourceContent || FindPaint(targetButton) is not { } targetContent ||
            FindPaint(rows[start + 1].Button) is not { } nextContent) return RejectPreview();
        var sourcePaint = new PinCardPaint(sourceButton, origin.Source, sourceContent);
        var nextPaint = new PinCardPaint(rows[start + 1].Button, rows[start + 1].Row, nextContent);
        var targetPaint = new PinCardPaint(targetButton, target, targetContent);

        List<PinCardPaint> desired = [];
        for (var index = start + 1; index < end + (after ? 1 : 0); index++)
        {
            var item = rows[index];
            if (FindPaint(item.Button) is not { } paint) return RejectPreview();
            desired.Add(new(item.Button, item.Row, paint));
        }
        if (_pinDropPreview is { } active && SamePinSlot(active) && OwnsSamePaint(active.Source, sourcePaint) &&
            OwnsSamePaint(active.Next, nextPaint) && OwnsSamePaint(active.TargetPaint, targetPaint) &&
            active.Vacancy == vacancy && desired.Count == active.Shifted.Count &&
            desired.Zip(active.Shifted).All(pair => OwnsSamePaint(pair.First, pair.Second.Paint) &&
                ReferenceEquals(pair.First.Content.RenderTransform, pair.Second.Transform)))
        {
            active.Placement = placement;
            active.Visible = visibleRows;
            _pinDropLayoutDirty = false;
            return true;
        }

        ClearPinDropPreview();
        if (desired.Any(item => item.Content.RenderTransform is not null)) return false;
        // Shift only the card paint, not the button hit plane or the layout.
        var shifted = desired.Select(item => new ShiftedPinCard(item, new TranslateTransform(0, -vacancy))).ToArray();
        _pinDropPreview = new(sourcePaint, nextPaint, targetPaint, placement, vacancy, visibleRows, shifted);
        _pinDropLayoutDirty = false;
        RecentThreadScroll.LayoutUpdated += InvalidatePinDropLayout;
        RecentThreadScroll.DetachedFromVisualTree += ClearDetachedPinDropPreview;
        sourceButton.PreviewHitPlane = true;
        targetButton.PreviewHitPlane = true;
        sourceButton.Classes.Add("pinDropSource");
        foreach (var item in shifted)
        {
            item.Paint.Button.PreviewHitPlane = true;
            item.Paint.Button.Classes.Add("pinDropShift");
            item.Paint.Content.SetCurrentValue(Visual.RenderTransformProperty, item.Transform);
        }
        return true;

        bool SamePinSlot(PinDropPreview cached) => ReferenceEquals(cached.Target, targetButton) &&
            ReferenceEquals(cached.Placement.Origin, origin) && ReferenceEquals(cached.Placement.Target, target) &&
            cached.Placement.After == after;

        bool StillMounted(PinCardPaint item) => item.Button.IsEffectivelyVisible && item.Button.IsArrangeValid &&
            item.Content.IsArrangeValid && item.Button.Classes.Contains("threadRow") &&
            ReferenceEquals(item.Button.DataContext, item.Row) && RecentThreadScroll.IsVisualAncestorOf(item.Button) &&
            ReferenceEquals(FindPaint(item.Button), item.Content);

        bool RejectPreview()
        {
            ClearPinDropPreview();
            return false;
        }

        static bool OwnsSamePaint(PinCardPaint a, PinCardPaint b) =>
            ReferenceEquals(a.Button, b.Button) && ReferenceEquals(a.Row, b.Row) && ReferenceEquals(a.Content, b.Content);
    }

    private void InvalidatePinDropLayout(object? sender, EventArgs args) => _pinDropLayoutDirty = true;

    private void ClearDetachedPinDropPreview(object? sender, VisualTreeAttachmentEventArgs args) => ClearPinDropPreview();

    private void ClearPinDropPreview(Button? exceptUnlessTarget = null)
    {
        if (_pinDropPreview is not { } preview ||
            exceptUnlessTarget is not null && !ReferenceEquals(preview.Target, exceptUnlessTarget)) return;
        _pinDropPreview = null;
        _pinDropLayoutDirty = false;
        RecentThreadScroll.LayoutUpdated -= InvalidatePinDropLayout;
        RecentThreadScroll.DetachedFromVisualTree -= ClearDetachedPinDropPreview;
        preview.Source.Button.PreviewHitPlane = false;
        preview.Target.PreviewHitPlane = false;
        preview.Source.Button.Classes.Remove("pinDropSource");
        foreach (var item in preview.Shifted)
        {
            item.Paint.Button.PreviewHitPlane = false;
            if (ReferenceEquals(item.Paint.Content.RenderTransform, item.Transform))
                item.Paint.Content.SetCurrentValue(Visual.RenderTransformProperty, null);
            item.Paint.Button.Classes.Remove("pinDropShift");
        }
    }

    private static ContentPresenter? FindPaint(Button button) => button.GetVisualDescendants().OfType<ContentPresenter>()
        .FirstOrDefault(child => ReferenceEquals(child.TemplatedParent, button) && child.Name == "PART_ContentPresenter");
}
