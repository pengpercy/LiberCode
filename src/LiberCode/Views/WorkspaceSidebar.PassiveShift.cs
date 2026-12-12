using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    private static readonly TimeSpan SidebarShiftWindow = TimeSpan.FromMilliseconds(500);
    private TimeProvider _sidebarShiftClock = TimeProvider.System;
    private Point? _sidebarPointerAim;
    private string? _sidebarAimRow;
    private string? _sidebarShiftTarget;
    private long _sidebarShiftAt;
    private long? _sidebarOwnInputAt;
    private IPointer? _sidebarBlockedPointer;

    private void InitializePassiveSidebarShift()
    {
        AddHandler(PointerMovedEvent, TrackSidebarMouseAim, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, TrackOtherSidebarMouseInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, FinishSidebarPointerGuard, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, TrackSidebarKeyInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => ObserveOwnSidebarInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        LayoutUpdated += (_, _) => RefreshSidebarAimAfterLayout();
        PointerExited += (_, args) => { if (args.Pointer.Type == PointerType.Mouse) ClearSidebarAim(); };
    }

    private void ResetPassiveSidebarShift()
    {
        ClearSidebarAim();
        _sidebarOwnInputAt = null;
        _sidebarBlockedPointer = null;
    }

    private void ClearSidebarAim()
    {
        _sidebarPointerAim = null;
        _sidebarAimRow = null;
        _sidebarShiftTarget = null;
    }

    private static Button? NativeConversationRow(Visual? visual) => visual?.GetSelfAndVisualAncestors()
        .OfType<Button>().FirstOrDefault(button => button.IsEffectivelyVisible &&
            button.Classes.Contains("threadRow") && button.DataContext is ThreadRow);

    private string? SidebarRowAt(Point point) => (NativeConversationRow(this.InputHitTest(point) as Visual)?.DataContext as ThreadRow)
        ?.Thread.ThreadId;

    private void TrackSidebarMouseAim(object? sender, PointerEventArgs args)
    {
        if (args.Pointer.Type != PointerType.Mouse || args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = args.GetPosition(this);
        if (_sidebarPointerAim is { } anchor && IsStationary(anchor, point)) return;
        _sidebarPointerAim = point;
        _sidebarAimRow = SidebarRowAt(point);
        _sidebarShiftTarget = null; // An intentional reposition is free to act immediately.
    }

    private void TrackOtherSidebarMouseInput(object? sender, PointerPressedEventArgs args)
    {
        if (args.Pointer.Type != PointerType.Mouse) return;
        if (ReferenceEquals(_sidebarBlockedPointer, args.Pointer)) _sidebarBlockedPointer = null;
        if (NativeConversationRow(args.Source as Visual) is null) ObserveOwnSidebarInput();
    }

    private void FinishSidebarPointerGuard(object? sender, PointerReleasedEventArgs args)
    {
        if (!ReferenceEquals(_sidebarBlockedPointer, args.Pointer)) return;
        _sidebarBlockedPointer = null;
        args.Handled = true;
    }

    private void TrackSidebarKeyInput(object? sender, KeyEventArgs args)
    {
        if (args.Source is TextBox && args.Key != Key.Enter &&
            (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) == 0) return;
        ObserveOwnSidebarInput();
    }

    private void ObserveOwnSidebarInput()
    {
        _sidebarOwnInputAt = _sidebarShiftClock.GetTimestamp();
        _sidebarShiftTarget = null;
    }

    private void RefreshSidebarAimAfterLayout()
    {
        if (_sidebarPointerAim is not { } point || _dragStart is not null || _dragging is not null) return;
        RefreshSidebarAim(SidebarRowAt(point));
    }

    private void RefreshSidebarAim(string? current)
    {
        if (current is null) return; // Recycled containers can be absent for an intermediate layout pass.
        if (_sidebarAimRow is { } previous && previous != current)
        {
            var now = _sidebarShiftClock.GetTimestamp();
            _sidebarShiftTarget = _sidebarOwnInputAt is { } input &&
                _sidebarShiftClock.GetElapsedTime(input, now) < SidebarShiftWindow ? null : current;
            _sidebarShiftAt = now;
        }
        _sidebarAimRow = current;
    }

    private bool DropsPassivelyShiftedPress(PointerPressedEventArgs args, ThreadRow row)
    {
        if (args.Pointer.Type != PointerType.Mouse ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return false;
        var point = args.GetPosition(this);
        if (args.KeyModifiers == KeyModifiers.None && _sidebarPointerAim is { } anchor && IsStationary(anchor, point))
        {
            RefreshSidebarAim(row.Thread.ThreadId);
            if (_sidebarShiftTarget == row.Thread.ThreadId &&
                _sidebarShiftClock.GetElapsedTime(_sidebarShiftAt, _sidebarShiftClock.GetTimestamp()) < SidebarShiftWindow)
            {
                _sidebarBlockedPointer = args.Pointer;
                args.Handled = true;
                return true;
            }
        }
        // Modifier selection, a deliberate new aim, or a normal row press can
        // lead to a local operation/drag; their resulting layout is not passive.
        ObserveOwnSidebarInput();
        _sidebarPointerAim = point;
        _sidebarAimRow = row.Thread.ThreadId;
        return false;
    }

    private static bool IsStationary(Point left, Point right) => Math.Abs(left.X - right.X) + Math.Abs(left.Y - right.Y) <= 3;
}
