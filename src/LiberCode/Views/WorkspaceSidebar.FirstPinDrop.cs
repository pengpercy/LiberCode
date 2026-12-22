using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private MainWindowViewModel.FirstSidebarPinDrag? _firstPinDrag;

    private MainWindowViewModel.FirstSidebarPinDrag? ResolveFirstPinDrop(object? sender, DragEventArgs args)
    {
        if (!ReferenceEquals(sender, PinnedDragLabel) || !PinnedDragLabel.IsEffectivelyVisible ||
            !PinnedDragLabel.IsAttachedToVisualTree() || _firstPinDrag is not { } origin ||
            Workspace is not { } owner || _rowDrag is not { PinToken: not null } drag ||
            ResolveRowDrop(args.DataTransfer, consume: false) is not { } source ||
            !ReferenceEquals(origin, _firstPinDrag) || !drag.Press.Matches(owner, source.ThreadId) ||
            !ReferenceEquals(source, origin.Row.Thread) || !owner.OwnsFirstSidebarPin(origin)) return null;
        var at = args.GetPosition(PinnedDragLabel);
        return (at.X >= 0 && at.X < PinnedDragLabel.Bounds.Width && at.Y >= 0 && at.Y < PinnedDragLabel.Bounds.Height) ? origin : null;
    }

    private void DragOverFirstPin(object? sender, DragEventArgs args)
    {
        args.Handled = true;
        args.DragEffects = ResolveFirstPinDrop(sender, args) is null ? DragDropEffects.None : DragDropEffects.Move;
    }

    private void DropFirstPin(object? sender, DragEventArgs args)
    {
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        var origin = ResolveFirstPinDrop(sender, args);
        if (origin is null || Workspace is not { } owner) return;
        // Consume this one-shot drag before any DB/UI mutation can reenter.
        // Retain the inert marker until transport cleanup so detach can also
        // hide the label if remount intervenes before the native loop returns.
        _rowDrag = null;
        if (owner.CommitFirstSidebarPin(origin)) args.DragEffects = DragDropEffects.Move;
    }
}
