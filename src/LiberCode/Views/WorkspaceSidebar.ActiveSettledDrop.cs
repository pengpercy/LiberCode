using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private MainWindowViewModel.ActiveSettledDrag? _activeSettledOrigin;
    private sealed record ActiveSettledShift(Button Button, ContentPresenter Paint, bool Hit);
    private sealed record ActiveSettledPreview(Button Target, MainWindowViewModel.ActiveSettledPlacement Placement,
        IReadOnlyList<ActiveSettledShift> Shifted);
    private ActiveSettledPreview? _activeSettledPreview;

    private bool TryPreviewActiveToSettled(Button target, ThreadRow row, ThreadRecord source, bool after)
    {
        if (Workspace is not { } vm || _activeSettledOrigin is not { } origin ||
            !ReferenceEquals(origin.Source.Thread, source) || !SettledShelfRows.IsVisualAncestorOf(target) ||
            vm.PlanActiveToSettled(origin, row, after) is not { } placement)
        {
            ClearActiveSettledPreview();
            return false;
        }
        if (_activeSettledPreview is { } prior && ReferenceEquals(prior.Target, target) && prior.Placement.After == after)
            return true;
        ClearActiveSettledPreview();

        var active = RecentThreadScroll.GetVisualDescendants().OfType<SessionRowButton>().Cast<Button>()
            .Where(b => b.IsEffectivelyVisible && b.DataContext is ThreadRow item && !item.Thread.IsPinned &&
                !item.Thread.IsSettled && b.Bounds.Height > 0).OrderBy(b => Position(b)).ToArray();
        var settled = SettledShelfRows.GetVisualDescendants().OfType<SessionRowButton>().Cast<Button>()
            .Where(b => b.IsEffectivelyVisible && b.DataContext is ThreadRow && b.Bounds.Height > 0)
            .OrderBy(b => Position(b)).ToArray();
        var originButton = active.FirstOrDefault(b => ReferenceEquals(b.DataContext, origin.Source));
        var at = Array.IndexOf(settled, target);
        if (originButton is null || at < 0) return false;
        var full = Pitch(active, originButton);
        var insert = Pitch(settled, target);
        if (!double.IsFinite(full) || !double.IsFinite(insert) || full <= insert || insert <= 0) return false;
        var lift = active.Length == 1 ? full - insert : full;

        IEnumerable<Button> VisibleRows(ItemsControl rows) => rows.GetVisualDescendants().OfType<SessionRowButton>().Cast<Button>()
            .Where(b => b.IsEffectivelyVisible && b.DataContext is ThreadRow && b.Bounds.Height > 0);
        var liftOnly = active.Skip(Array.IndexOf(active, originButton) + 1)
            .Append(RunningShelfHeader).Concat(VisibleRows(RunningShelfRows))
            .Concat(SnoozedShelfHeader.IsEffectivelyVisible ? new Button[] { SnoozedShelfHeader } : Array.Empty<Button>())
            .Concat(VisibleRows(SnoozedShelfRows)).Append(SettledShelfHeader);
        var all = liftOnly.Select(button => (button, -lift)).Concat(settled.Select((button, index) =>
            (button, index < at + (after ? 1 : 0) ? -lift : -lift + insert))).ToArray();
        var shifted = new List<ActiveSettledShift>();
        foreach (var (button, _) in all)
        {
            if (FindPaint(button) is not { RenderTransform: null } paint) return false;
            shifted.Add(new(button, paint, paint.IsHitTestVisible));
        }
        _activeSettledPreview = new(target, placement, shifted);
        for (var i = 0; i < shifted.Count; i++)
        {
            var shift = shifted[i];
            if (shift.Button is SessionRowButton session) session.PreviewHitPlane = true;
            shift.Button.Classes.Add("activeDropIntoSettledShift");
            shift.Paint.SetCurrentValue(InputElement.IsHitTestVisibleProperty, false);
            shift.Paint.SetCurrentValue(Visual.RenderTransformProperty, new TranslateTransform(0, all[i].Item2));
        }
        return true;

        double Position(Button button) => button.TranslatePoint(default, this)?.Y ?? double.NaN;
        double Pitch(Button[] lane, Button button)
        {
            var index = Array.IndexOf(lane, button);
            var measured = index + 1 < lane.Length ? Position(lane[index + 1]) - Position(button)
                : index > 0 ? Position(button) - Position(lane[index - 1]) : double.NaN;
            return double.IsFinite(measured) && measured >= button.Bounds.Height && measured <= button.Bounds.Height + 16
                ? measured : button.Bounds.Height + button.Margin.Top + button.Margin.Bottom;
        }
    }

    private void ClearActiveSettledPreview(Button? target = null)
    {
        if (_activeSettledPreview is not { } preview || target is not null && !ReferenceEquals(preview.Target, target)) return;
        _activeSettledPreview = null;
        foreach (var shift in preview.Shifted)
        {
            if (shift.Button is SessionRowButton session) session.PreviewHitPlane = false;
            shift.Button.Classes.Remove("activeDropIntoSettledShift");
            shift.Paint.SetCurrentValue(Visual.RenderTransformProperty, null);
            shift.Paint.SetCurrentValue(InputElement.IsHitTestVisibleProperty, shift.Hit);
        }
    }
}
