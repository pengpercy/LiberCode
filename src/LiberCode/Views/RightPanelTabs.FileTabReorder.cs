using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private const double FileTabDragThreshold = 7;

    private sealed record FileTabPress(
        IPointer Pointer, Button Source, InlineFileReference File, MainWindowViewModel Owner,
        Point Origin, Func<InlineFileReference, bool, bool> Move)
    {
        internal bool Dragging { get; set; }
    }

    private FileTabPress? _fileTabPress;

    private void WireInspectorFileTabReorder()
    {
        var strip = InspectorOpenFileTabsScroll;
        WireInspectorFileTabMiddleClose();
        strip.AddHandler(PointerPressedEvent, BeginFileTabPress, RoutingStrategies.Tunnel);
        strip.AddHandler(PointerMovedEvent, MoveFileTabPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        strip.AddHandler(PointerReleasedEvent, ReleaseFileTabPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        strip.PointerCaptureLost += (_, args) =>
        {
            if (_fileTabPress is { Dragging: true } press && ReferenceEquals(args.Pointer, press.Pointer) &&
                !ReferenceEquals(press.Pointer.Captured, strip))
                ClearFileTabPress();
        };
        strip.DetachedFromVisualTree += (_, _) => ClearFileTabPress();
        DataContextChanged += (_, _) => ClearFileTabPress();
    }

    private Button? OwnedFileTabButton(Visual? hit)
    {
        for (var visual = hit; visual is not null && InspectorOpenFileTabs.IsVisualAncestorOf(visual);
             visual = visual.GetVisualParent())
        {
            if (visual is Button { Tag: InlineFileReference file, DataContext: InspectorOpenFileTab tab,
                    IsEffectivelyEnabled: true, IsEffectivelyVisible: true } button &&
                ReferenceEquals(file, tab.File))
                return button;
        }

        return null;
    }

    private bool OwnsFileTabPress(FileTabPress press) =>
        ReferenceEquals(DataContext, press.Owner) && ReferenceEquals(press.Source.Tag, press.File) &&
        ReferenceEquals(OwnedFileTabButton(press.Source), press.Source);

    private void BeginFileTabPress(object? sender, PointerPressedEventArgs args)
    {
        var strip = InspectorOpenFileTabsScroll;
        if (args.Pointer.Type != PointerType.Mouse ||
            args.GetCurrentPoint(strip).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;

        ClearFileTabPress();
        if (args.KeyModifiers != KeyModifiers.None || DataContext is not MainWindowViewModel owner ||
            OwnedFileTabButton(args.Source as Visual) is not { Tag: InlineFileReference file } source ||
            owner.CaptureInspectorFileTabReorder(file) is not { } move)
            return;

        // Leave normal pointer press, native capture and click behavior with Button until motion.
        _fileTabPress = new(args.Pointer, source, file, owner, args.GetPosition(strip), move);
    }

    private void MoveFileTabPress(object? sender, PointerEventArgs args)
    {
        if (_fileTabPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        var strip = InspectorOpenFileTabsScroll;
        var ownsCapture = press.Dragging
            ? ReferenceEquals(args.Pointer.Captured, strip)
            // Avalonia can initially capture a tab's ContentPresenter, not the Button.
            : args.Pointer.Captured is Visual captured && ReferenceEquals(OwnedFileTabButton(captured), press.Source);
        if (!args.GetCurrentPoint(strip).Properties.IsLeftButtonPressed || !OwnsFileTabPress(press) || !ownsCapture)
        {
            ClearFileTabPress();
            return;
        }

        if (!press.Dragging)
        {
            var movement = args.GetPosition(strip) - press.Origin;
            if (Math.Abs(movement.X) < FileTabDragThreshold || Math.Abs(movement.X) < Math.Abs(movement.Y))
                return;

            // Retire the original native press. The sibling capture-lost event
            // can be synchronous, before this press owns strip capture.
            args.Pointer.Capture(strip);
            if (!ReferenceEquals(args.Pointer.Captured, strip))
            {
                ClearFileTabPress();
                return;
            }
            press.Dragging = true;
        }

        args.Handled = true;
    }

    private void ReleaseFileTabPress(object? sender, PointerReleasedEventArgs args)
    {
        if (_fileTabPress is not { } press || !ReferenceEquals(args.Pointer, press.Pointer)) return;
        var strip = InspectorOpenFileTabsScroll;
        if (args.GetCurrentPoint(strip).Properties.IsLeftButtonPressed) return;
        if (!press.Dragging)
        {
            ClearFileTabPress();
            return;
        }

        args.Handled = true;
        Button? target = null;
        if (ReferenceEquals(args.Pointer.Captured, strip) && OwnsFileTabPress(press))
        {
            var point = args.GetPosition(strip);
            if (new Rect(strip.Bounds.Size).Contains(point))
                target = OwnedFileTabButton(strip.InputHitTest(point) as Visual);
        }

        if (target is not null && !ReferenceEquals(press.Source, target) && target.Tag is InlineFileReference file)
        {
            var after = args.GetPosition(target).X >= target.Bounds.Width / 2;
            ClearFileTabPress();
            press.Move(file, after);
        }
        else
            ClearFileTabPress();
    }

    private void ClearFileTabPress()
    {
        var press = _fileTabPress;
        _fileTabPress = null;
        if (press is { Dragging: true } && ReferenceEquals(press.Pointer.Captured, InspectorOpenFileTabsScroll))
            press.Pointer.Capture(null);
    }
}
