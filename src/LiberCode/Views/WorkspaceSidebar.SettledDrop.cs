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
    private sealed record SettledShift(Button Owner, ContentPresenter Paint, bool PaintHitTest);
    private sealed record SettledDropPreview(SessionRowButton Target, MainWindowViewModel.PinDragPlacement Placement,
        IReadOnlyList<SettledShift> Shifted);
    private SettledDropPreview? _settledDropPreview;

    private bool TryShowSettledDropPreview(Button button, ThreadRow target, ThreadRecord source, bool after)
    {
        if (Workspace is not { } workspace || _pinDragOrigin is not { Source.Thread.IsSettled: true } origin ||
            !ReferenceEquals(source, origin.Source.Thread) || button is not SessionRowButton targetButton ||
            !RecentThreadScroll.IsVisualAncestorOf(targetButton) ||
            workspace.PlanPinToActive(origin, target, after) is not { } placement)
        {
            ClearSettledDropPreview();
            return false;
        }
        if (_settledDropPreview is { } current && ReferenceEquals(current.Target, targetButton) &&
            ReferenceEquals(current.Placement.Target, target) && current.Placement.After == after)
            return true;
        ClearSettledDropPreview();

        var rows = RecentThreadScroll.GetVisualDescendants().OfType<SessionRowButton>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                row.DataContext is ThreadRow { Thread.IsPinned: false, Thread.IsSettled: false } item &&
                workspace.VisibleRecentThreads.Any(visible => ReferenceEquals(visible, item)))
            .Select(row => (Button: row, Y: row.TranslatePoint(default, RecentThreadScroll)?.Y))
            .Where(row => row.Y.HasValue).OrderBy(row => row.Y).ToArray();
        var index = Array.FindIndex(rows, row => ReferenceEquals(row.Button, targetButton));
        if (index < 0 || !SettledShelfHeader.IsEffectivelyVisible) return false;
        // Reserve a full Active card, never the height of the slim source row.
        var pitch = targetButton.Bounds.Height + targetButton.Margin.Top + targetButton.Margin.Bottom;
        if (index + 1 < rows.Length && rows[index + 1].Y - rows[index].Y is { } measured &&
            measured >= targetButton.Bounds.Height && measured <= targetButton.Bounds.Height + 16)
            pitch = measured;
        if (!double.IsFinite(pitch) || pitch <= 0) return false;

        List<SettledShift> shifted = [];
        foreach (var card in rows.Skip(index + (after ? 1 : 0)).Select(row => (Button)row.Button).Append(SettledShelfHeader))
        {
            if (FindPaint(card) is not { RenderTransform: null } paint) return false;
            shifted.Add(new(card, paint, paint.IsHitTestVisible));
        }
        _settledDropPreview = new(targetButton, placement, shifted);
        targetButton.PreviewHitPlane = true;
        foreach (var card in shifted)
        {
            if (card.Owner is SessionRowButton active) active.PreviewHitPlane = true;
            card.Owner.Classes.Add("settledDropShift");
            card.Paint.SetCurrentValue(InputElement.IsHitTestVisibleProperty, false);
            card.Paint.SetCurrentValue(Visual.RenderTransformProperty, new TranslateTransform(0, pitch));
        }
        return true;
    }

    private void ClearSettledDropPreview(Button? onlyTarget = null)
    {
        if (_settledDropPreview is not { } preview ||
            onlyTarget is not null && !ReferenceEquals(preview.Target, onlyTarget)) return;
        _settledDropPreview = null;
        preview.Target.PreviewHitPlane = false;
        foreach (var card in preview.Shifted)
        {
            if (card.Owner is SessionRowButton active) active.PreviewHitPlane = false;
            card.Owner.Classes.Remove("settledDropShift");
            card.Paint.SetCurrentValue(Visual.RenderTransformProperty, null);
            card.Paint.SetCurrentValue(InputElement.IsHitTestVisibleProperty, card.PaintHitTest);
        }
    }
}
