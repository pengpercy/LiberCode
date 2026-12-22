using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record PendingDiffAddition(object Receipt, MainWindowViewModel Owner,
        MainWindowViewModel.DiffReadingMemoryScope Scope, int Frame, DiffFileGroupViewModel File);

    private PendingDiffAddition? _pendingDiffAddition;

    private void TryRevealDiffAddition(MainWindowViewModel owner, MainWindowViewModel.DiffReadingScope route,
        MainWindowViewModel.DiffReadingMemoryScope memory, int frame, DiffFileGroupViewModel file, object receipt, string number)
    {
        if (_pendingDiffAddition is { } previous && ReferenceEquals(previous.Receipt, receipt))
        {
            if (!ReferenceEquals(previous.Owner, owner) || previous.Scope != memory || previous.Frame != frame ||
                !ReferenceEquals(previous.File, file))
            {
                Retire();
                return;
            }
        }
        else _pendingDiffAddition = new(receipt, owner, memory, frame, file);

        // A range is not a request to disclose the body. Wait only for the
        // user to expand the same file in the same final comparison frame.
        if (!file.IsExpanded || file.IsWaitingForDiffLines) return;
        var lines = file.Lines.Where(line => line.IsAddition && line.Number == number).Take(2).ToArray();
        if (lines.Length != 1)
        {
            Retire();
            return;
        }

        var scroll = InspectorDiffScroll;
        if (!scroll.IsEffectivelyVisible || !scroll.IsArrangeValid || scroll.Viewport.Height <= 0 ||
            !ReferenceEquals(_workspace, owner) || owner.CurrentDiffReadingScope != route ||
            owner.CurrentDiffReadingMemoryScope != memory || owner.CurrentDiffReadingMemoryFrame != frame ||
            !file.IsShown || !owner.InspectorDiffFiles.Contains(file) ||
            owner.DeferredDiffAddition is not { } current || !ReferenceEquals(current.Receipt, receipt)) return;

        var rows = scroll.GetVisualDescendants().OfType<Grid>().Where(row =>
            row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible && row.IsArrangeValid && row.Bounds.Height > 0 &&
            row.DataContext is DiffLine { IsAddition: true } line && line.Number == number &&
            ReferenceEquals(row.GetVisualAncestors().OfType<StackPanel>()
                .FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")?.DataContext, file)).Take(2).ToArray();
        if (rows.Length == 0) return;
        if (rows is not [var target] || target.TranslatePoint(default, scroll) is not { } at ||
            !double.IsFinite(at.Y))
        {
            Retire();
            return;
        }

        var y = Math.Clamp(scroll.Offset.Y + at.Y + target.Bounds.Height / 2 - scroll.Viewport.Height / 2,
            0, scroll.ScrollBarMaximum.Y);
        Retire();
        _pendingReadingBody = null;
        _diffReadingOwner = owner;
        _visibleDiffReadingRoute = route;
        _visibleDiffReadingScope = memory;
        _restoredDiffReadingFrame = frame;
        _diffReadingRestored = true;
        owner.SetDiffReadingPosition(memory, y, anchor: null);
        scroll.Offset = new Vector(scroll.Offset.X, y);

        void Retire()
        {
            _pendingDiffAddition = null;
            if (owner.DeferredDiffAddition is { } exact && ReferenceEquals(exact.Receipt, receipt))
                owner.CancelDeferredDiffReveal();
        }
    }
}
