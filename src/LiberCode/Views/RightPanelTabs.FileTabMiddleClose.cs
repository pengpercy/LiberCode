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
    private sealed record FileTabMiddlePress(IPointer Pointer, Button Button, InspectorOpenFileTab Tab,
        InlineFileReference File, MainWindowViewModel Workspace, Window Window, Func<bool> Current)
    {
        internal bool Canceled { get; set; }
    }

    private FileTabMiddlePress? _fileTabMiddlePress;
    private Window? _middleFileTabWindow;
    private Visual[] _middleFileTabAncestors = [];

    private void WireInspectorFileTabMiddleClose()
    {
        var strip = InspectorOpenFileTabsScroll;
        strip.AttachedToVisualTree += (_, _) => MountFileTabMiddleClose();
        strip.DetachedFromVisualTree += (_, _) => UnmountFileTabMiddleClose();
        DataContextChanged += (_, _) => ClearFileTabMiddlePress();
    }

    private void MountFileTabMiddleClose()
    {
        UnmountFileTabMiddleClose();
        var strip = InspectorOpenFileTabsScroll;
        if (TopLevel.GetTopLevel(strip) is not Window window) return;
        _middleFileTabWindow = window;
        // Listen on the actual mounted host, not solely the strip. A release
        // outside the tab row consumes the press without claiming pointer
        // capture (which belongs to existing native/left-drag behavior).
        window.AddHandler(PointerPressedEvent, BeginFileTabMiddlePress, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(PointerMovedEvent, MoveFileTabMiddlePress, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(PointerReleasedEvent, ReleaseFileTabMiddlePress, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.Deactivated += MiddleFileTabWindowDeactivated;
        window.PointerExited += MiddleFileTabWindowExited;
        _middleFileTabAncestors = strip.GetVisualAncestors().Prepend(strip).Distinct().ToArray();
        foreach (var visual in _middleFileTabAncestors) visual.PropertyChanged += MiddleFileTabVisibilityChanged;
    }

    private void UnmountFileTabMiddleClose()
    {
        ClearFileTabMiddlePress();
        foreach (var visual in _middleFileTabAncestors) visual.PropertyChanged -= MiddleFileTabVisibilityChanged;
        _middleFileTabAncestors = [];
        if (_middleFileTabWindow is not { } window) return;
        _middleFileTabWindow = null;
        window.RemoveHandler(PointerPressedEvent, BeginFileTabMiddlePress);
        window.RemoveHandler(PointerMovedEvent, MoveFileTabMiddlePress);
        window.RemoveHandler(PointerReleasedEvent, ReleaseFileTabMiddlePress);
        window.Deactivated -= MiddleFileTabWindowDeactivated;
        window.PointerExited -= MiddleFileTabWindowExited;
    }

    private void MiddleFileTabWindowDeactivated(object? sender, EventArgs args) => ClearFileTabMiddlePress();
    private void MiddleFileTabWindowExited(object? sender, PointerEventArgs args)
    {
        if (ReferenceEquals(args.Source, sender)) ClearFileTabMiddlePress();
    }
    private void MiddleFileTabVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == Visual.IsVisibleProperty && sender is Visual { IsVisible: false })
            ClearFileTabMiddlePress();
    }

    private bool OwnsFileTabMiddlePress(FileTabMiddlePress press) =>
        ReferenceEquals(DataContext, press.Workspace) && ReferenceEquals(_workspace, press.Workspace) &&
        InspectorOpenFileTabsScroll.IsEffectivelyVisible && press.Window.IsVisible && press.Window.IsActive &&
        ReferenceEquals(_middleFileTabWindow, press.Window) &&
        ReferenceEquals(TopLevel.GetTopLevel(InspectorOpenFileTabsScroll), press.Window) &&
        ReferenceEquals(TopLevel.GetTopLevel(press.Button), press.Window) &&
        ReferenceEquals(press.Button.DataContext, press.Tab) && ReferenceEquals(press.Button.Tag, press.File) &&
        ReferenceEquals(OwnedFileTabButton(press.Button), press.Button) && press.Current();

    private Button? MiddleTabAt(PointerEventArgs args)
    {
        var strip = InspectorOpenFileTabsScroll;
        var point = args.GetPosition(strip);
        return new Rect(strip.Bounds.Size).Contains(point)
            ? OwnedFileTabButton(strip.InputHitTest(point) as Visual) : null;
    }

    private void BeginFileTabMiddlePress(object? sender, PointerPressedEventArgs args)
    {
        var strip = InspectorOpenFileTabsScroll;
        var properties = args.GetCurrentPoint(strip).Properties;
        if (args.Pointer.Type != PointerType.Mouse ||
            properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonPressed)
        {
            if (_fileTabMiddlePress is not null) ClearFileTabMiddlePress();
            return;
        }
        ClearFileTabMiddlePress();
        if (OwnedFileTabButton(args.Source as Visual) is not { Tag: InlineFileReference file, DataContext: InspectorOpenFileTab tab } button ||
            !ReferenceEquals(MiddleTabAt(args), button)) return;

        // Suppress the native middle-button default on this tab, not on
        // file contents/editors. Capture only this exact owned local gesture.
        args.Handled = true;
        if (args.KeyModifiers != KeyModifiers.None || properties.IsLeftButtonPressed || properties.IsRightButtonPressed ||
            DataContext is not MainWindowViewModel owner || !ReferenceEquals(_workspace, owner) ||
            TopLevel.GetTopLevel(button) is not Window window ||
            owner.CaptureInspectorFileTabMiddleClose(file) is not { } current) return;
        var press = new FileTabMiddlePress(args.Pointer, button, tab, file, owner, window, current);
        if (OwnsFileTabMiddlePress(press)) _fileTabMiddlePress = press;
    }

    private void MoveFileTabMiddlePress(object? sender, PointerEventArgs args)
    {
        if (_fileTabMiddlePress is not { } press || !ReferenceEquals(press.Pointer, args.Pointer)) return;
        var strip = InspectorOpenFileTabsScroll;
        var properties = args.GetCurrentPoint(strip).Properties;
        if (!properties.IsMiddleButtonPressed || !OwnsFileTabMiddlePress(press)) { ClearFileTabMiddlePress(); return; }
        if (!ReferenceEquals(MiddleTabAt(args), press.Button)) press.Canceled = true;
    }

    private void ReleaseFileTabMiddlePress(object? sender, PointerReleasedEventArgs args)
    {
        var strip = InspectorOpenFileTabsScroll;
        if (args.Pointer.Type != PointerType.Mouse ||
            args.GetCurrentPoint(strip).Properties.PointerUpdateKind != PointerUpdateKind.MiddleButtonReleased) return;
        if (_fileTabMiddlePress is not { } press || !ReferenceEquals(press.Pointer, args.Pointer))
        {
            if (MiddleTabAt(args) is not null) args.Handled = true;
            return;
        }

        args.Handled = true;
        var close = !press.Canceled && args.KeyModifiers == KeyModifiers.None &&
            OwnsFileTabMiddlePress(press) &&
            ReferenceEquals(MiddleTabAt(args), press.Button);
        ClearFileTabMiddlePress();
        // Consume first, then revalidate the exact mounted owner before
        // entering the existing save/close command.
        if (close && OwnsFileTabMiddlePress(press) && press.Workspace.CloseFileCommand.CanExecute(press.File))
            press.Workspace.CloseFileCommand.Execute(press.File);
    }

    private void RetireInvalidFileTabMiddlePress()
    {
        if (_fileTabMiddlePress is { } press && !OwnsFileTabMiddlePress(press))
            ClearFileTabMiddlePress();
    }

    private void ClearFileTabMiddlePress() => _fileTabMiddlePress = null;
}
