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
    private sealed record ShiftedPinCard(SessionRowButton Button, ContentPresenter Content);
    private sealed record PinDropPreview(SessionRowButton Source, SessionRowButton Target, MainWindowViewModel.PinDragPlacement Placement,
        IReadOnlyList<ShiftedPinCard> Shifted);
    private MainWindowViewModel.PinDragOrigin? _pinDragOrigin;
    private PinDropPreview? _pinDropPreview;

    private bool TryShowPinDropPreview(Button dropButton, ThreadRow target, ThreadRecord source, bool after)
    {
        if (dropButton is not SessionRowButton targetButton || Workspace is not { } owner || _pinDragOrigin is not { } origin ||
            !ReferenceEquals(origin.Source.Thread, source) || !RecentThreadScroll.IsVisualAncestorOf(targetButton) ||
            owner.PlanPinToActive(origin, target, after) is not { } placement)
        {
            ClearPinDropPreview();
            return false;
        }
        if (_pinDropPreview is { } active && ReferenceEquals(active.Target, targetButton) &&
            ReferenceEquals(active.Placement.Target, target) && active.Placement.After == after)
            return true;
        ClearPinDropPreview();

        // Shift only the card paint, not the button (our hit target) or the
        // layout. The vacant full slot stays under the original drag anchor.
        var rows = RecentThreadScroll.GetVisualDescendants().OfType<SessionRowButton>().Where(rowButton =>
                rowButton.IsEffectivelyVisible && rowButton.Classes.Contains("threadRow") &&
                rowButton.DataContext is ThreadRow row && owner.VisibleRecentThreads.Any(item => ReferenceEquals(item, row)))
            .Select(button => (Button: button, Y: button.TranslatePoint(default, RecentThreadScroll)?.Y))
            .Where(row => row.Y is not null).OrderBy(row => row.Y).Select(row => row.Button).ToArray();
        var start = Array.FindIndex(rows, button => ReferenceEquals(button.DataContext, origin.Source));
        var end = Array.IndexOf(rows, targetButton);
        if (start < 0 || end <= start || rows.Skip(start).Take(end - start + 1).Any(button =>
                button.DataContext is not ThreadRow row || row.Thread.ProjectId != source.ProjectId)) return false;
        var sourceButton = rows[start];
        var next = rows[start + 1];
        var vacancy = next.TranslatePoint(default, RecentThreadScroll)!.Value.Y -
            sourceButton.TranslatePoint(default, RecentThreadScroll)!.Value.Y;
        if (!double.IsFinite(vacancy) || vacancy < sourceButton.Bounds.Height || vacancy > sourceButton.Bounds.Height + 16 ||
            FindPaint(sourceButton) is null) return false;

        List<ShiftedPinCard> shifted = [];
        for (var index = start + 1; index < end + (after ? 1 : 0); index++)
        {
            if (FindPaint(rows[index]) is not { RenderTransform: null } paint) return false;
            shifted.Add(new(rows[index], paint));
        }
        _pinDropPreview = new(sourceButton, targetButton, placement, shifted);
        sourceButton.PreviewHitPlane = true;
        targetButton.PreviewHitPlane = true;
        sourceButton.Classes.Add("pinDropSource");
        foreach (var item in shifted)
        {
            item.Button.PreviewHitPlane = true;
            item.Button.Classes.Add("pinDropShift");
            item.Content.SetCurrentValue(Visual.RenderTransformProperty, new TranslateTransform(0, -vacancy));
        }
        return true;
    }

    private void ClearPinDropPreview(Button? exceptUnlessTarget = null)
    {
        if (_pinDropPreview is not { } preview ||
            exceptUnlessTarget is not null && !ReferenceEquals(preview.Target, exceptUnlessTarget)) return;
        _pinDropPreview = null;
        preview.Source.PreviewHitPlane = false;
        preview.Target.PreviewHitPlane = false;
        preview.Source.Classes.Remove("pinDropSource");
        foreach (var item in preview.Shifted)
        {
            item.Button.PreviewHitPlane = false;
            item.Content.SetCurrentValue(Visual.RenderTransformProperty, null);
            item.Button.Classes.Remove("pinDropShift");
        }
    }

    private static ContentPresenter? FindPaint(Button button) => button.GetVisualDescendants().OfType<ContentPresenter>()
        .FirstOrDefault(child => ReferenceEquals(child.TemplatedParent, button) && child.Name == "PART_ContentPresenter");
}
