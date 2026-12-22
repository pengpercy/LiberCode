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

    // At most two actual neighboring rows, never a collection-wide geometry scan.
    // Receipts belong to the deliberate pointer aim, not intermediate layout.
    // A small passive handoff uses the previous position of that exact mounted
    // row in the same list; absent/ambiguous geometry keeps the old guard.
    private sealed record SidebarNeighbor(string Thread, ItemsControl List, Button Row, double Top, double Height);
    private SidebarNeighbor? _sidebarAboveAim;
    private SidebarNeighbor? _sidebarBelowAim;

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
        _sidebarAboveAim = _sidebarBelowAim = null;
    }

    private static Button? NativeConversationRow(Visual? visual) => visual?.GetSelfAndVisualAncestors()
        .OfType<Button>().FirstOrDefault(button => button.IsEffectivelyVisible &&
            button.Classes.Contains("threadRow") && button.DataContext is ThreadRow);

    private Button? SidebarRowAt(Point point) => NativeConversationRow(this.InputHitTest(point) as Visual);

    private SidebarNeighbor? ReadSidebarNeighbor(Button? button)
    {
        if (button?.DataContext is not ThreadRow row || !RecentThreadScroll.IsVisualAncestorOf(button) ||
            !button.IsEffectivelyVisible || button.Bounds.Height <= 0 ||
            button.TranslatePoint(new Point(0, 0), this) is not { } top ||
            button.GetVisualAncestors().OfType<ItemsControl>().FirstOrDefault() is not { } list ||
            !double.IsFinite(top.Y) || !double.IsFinite(button.Bounds.Height)) return null;
        return new(row.Thread.ThreadId, list, button, top.Y, button.Bounds.Height);
    }

    private void CaptureSidebarNeighbors(Button? button, Point point)
    {
        _sidebarAboveAim = _sidebarBelowAim = null;
        if (ReadSidebarNeighbor(button) is not { } row) return;
        // Only look across the small, ordinary inter-row gap. A header, another
        // list, or an unmounted neighbor deliberately supplies no tolerance.
        if (point.Y - row.Top < row.Height / 2)
            _sidebarAboveAim = Probe(row.Top, -1);
        if (row.Top + row.Height - point.Y < row.Height / 2)
            _sidebarBelowAim = Probe(row.Top + row.Height, 1);

        SidebarNeighbor? Probe(double edge, int direction)
        {
            for (var distance = 1; distance <= 8; distance++)
            {
                var hit = SidebarRowAt(new Point(point.X, edge + direction * distance));
                if (hit is null || ReferenceEquals(hit, button)) continue;
                var neighbor = ReadSidebarNeighbor(hit);
                return neighbor is not null && neighbor.Thread != row.Thread &&
                    ReferenceEquals(neighbor.List, row.List) ? neighbor : null;
            }
            return null;
        }
    }

    private bool IsSmallSidebarHandoff(Button? button)
    {
        if (ReadSidebarNeighbor(button) is not { } current) return false;
        var previous = _sidebarAboveAim?.Thread == current.Thread ? _sidebarAboveAim :
            _sidebarBelowAim?.Thread == current.Thread ? _sidebarBelowAim : null;
        return previous is not null && ReferenceEquals(previous.List, current.List) &&
            ReferenceEquals(previous.Row, current.Row) &&
            Math.Abs(current.Top - previous.Top) * 2 < Math.Min(previous.Height, current.Height);
    }

    private void TrackSidebarMouseAim(object? sender, PointerEventArgs args)
    {
        if (args.Pointer.Type != PointerType.Mouse || args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var point = args.GetPosition(this);
        if (_sidebarPointerAim is { } anchor && IsStationary(anchor, point)) return;
        _sidebarPointerAim = point;
        var row = SidebarRowAt(point);
        _sidebarAimRow = (row?.DataContext as ThreadRow)?.Thread.ThreadId;
        CaptureSidebarNeighbors(row, point);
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
        _sidebarAboveAim = _sidebarBelowAim = null;
    }

    private void RefreshSidebarAimAfterLayout()
    {
        if (_sidebarPointerAim is not { } point || _dragStart is not null || _dragging is not null) return;
        RefreshSidebarAim((SidebarRowAt(point)?.DataContext as ThreadRow)?.Thread.ThreadId);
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
        // Do not replace the neighbor receipt during passive layouts. An
        // intermediate arrange may not realize the original neighbor and a
        // completed arrange already describes the new positions.
    }

    private bool DropsPassivelyShiftedPress(PointerPressedEventArgs args, ThreadRow row)
    {
        if (args.Pointer.Type != PointerType.Mouse ||
            args.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return false;
        var point = args.GetPosition(this);
        var button = SidebarRowAt(point);
        if ((button?.DataContext as ThreadRow)?.Thread.ThreadId != row.Thread.ThreadId ||
            !ReferenceEquals(button, NativeConversationRow(args.Source as Visual))) button = null;
        if (args.KeyModifiers == KeyModifiers.None && _sidebarPointerAim is { } anchor && IsStationary(anchor, point))
        {
            // The routed press remains authoritative for the existing guard.
            // A tolerance requires a matching actual hit compared with the
            // original deliberate aim's geometry, never a transient layout.
            RefreshSidebarAim(row.Thread.ThreadId);
            if (_sidebarShiftTarget == row.Thread.ThreadId && !IsSmallSidebarHandoff(button) &&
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
        CaptureSidebarNeighbors(button, point);
        return false;
    }

    private static bool IsStationary(Point left, Point right) => Math.Abs(left.X - right.X) + Math.Abs(left.Y - right.Y) <= 3;
}
