using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class TerminalCanvas
{
    private sealed record MouseDown(IPointer Pointer, TerminalMouseButton Button, TerminalTab Tab, long Revision,
        (int Row, int Col) Cell);
    private MouseDown? _mouseDown;
    private int _mouseReportsPending;

    private bool OwnsTerminalMouse(MainWindowViewModel owner, TerminalTab tab) =>
        ReferenceEquals(DataContext, owner) && ReferenceEquals(_boundSession, tab) && ReferenceEquals(Session, tab) &&
        IsFocused && IsEffectivelyVisible && _scrollOffset == 0 && ContextMenu?.IsOpen != true &&
        TopLevel.GetTopLevel(this) is Window { IsActive: true, IsVisible: true } && owner.OwnsLocalTerminalMouse(tab);

    private void RetireTerminalMouse()
    {
        var previous = _mouseDown;
        _mouseDown = null;
        if (previous is not null && ReferenceEquals(previous.Pointer.Captured, this)) previous.Pointer.Capture(null);
        _boundSession?.ScreenBuffer.ResetMouseReportHistory();
    }

    private bool QueueMouseReport(MainWindowViewModel owner, TerminalTab tab, long revision,
        TerminalMouseAction action, TerminalMouseButton button, (int Row, int Col) cell)
    {
        if (_mouseReportsPending >= (action == TerminalMouseAction.Motion ? 28 : 32)) return false;
        if (tab.ScreenBuffer.EncodeMouseReport(action, button, cell.Row, cell.Col, expectedRevision: revision) is not { } packet)
            return false;
        var visit = _terminalAttachmentVisit;
        ++_mouseReportsPending;
        _ = Write();
        return true;

        async Task Write()
        {
            try
            {
                await _inputAttachment.Enqueue(async (attachment, token) =>
                {
                    Task? sent = null;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!token.IsCancellationRequested && _inputAttachment.IsCurrent(attachment) &&
                            visit == _terminalAttachmentVisit && OwnsTerminalMouse(owner, tab) &&
                            tab.ScreenBuffer.MouseReporting.Revision == revision)
                            sent = tab.SendOwnedMouseReportAsync(packet, revision, token);
                    });
                    if (sent is not null) await sent;
                });
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
            finally { --_mouseReportsPending; }
        }
    }

    private bool TryReportMousePress(PointerPressedEventArgs e)
    {
        if (e.Handled || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None ||
            _mouseDown is not null || _selecting || DataContext is not MainWindowViewModel owner ||
            _boundSession is not { } tab || !OwnsTerminalMouse(owner, tab)) return false;
        var position = e.GetPosition(this);
        if (!ContainsPrintedWebPoint(position)) return false;
        var button = e.GetCurrentPoint(this).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => TerminalMouseButton.Left,
            PointerUpdateKind.MiddleButtonPressed => TerminalMouseButton.Middle,
            PointerUpdateKind.RightButtonPressed => TerminalMouseButton.Right,
            _ => TerminalMouseButton.None
        };
        if (button == TerminalMouseButton.None) return false;
        var cell = PointToCell(position);
        var revision = tab.ScreenBuffer.MouseReporting.Revision;
        if (!QueueMouseReport(owner, tab, revision, TerminalMouseAction.Press, button, cell)) return false;
        _mouseDown = new(e.Pointer, button, tab, revision, cell);
        e.Pointer.Capture(this);
        e.Handled = true;
        return true;
    }

    private bool TryReportMouseMotion(PointerEventArgs e)
    {
        if (e.Handled || e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None ||
            DataContext is not MainWindowViewModel owner || _boundSession is not { } tab || !OwnsTerminalMouse(owner, tab)) return false;
        var position = e.GetPosition(this);
        if (!ContainsPrintedWebPoint(position)) return false;
        var mode = tab.ScreenBuffer.MouseReporting;
        if (_mouseDown is { } stale && (!ReferenceEquals(stale.Tab, tab) || stale.Revision != mode.Revision)) return false;
        var down = _mouseDown is { } active && ReferenceEquals(active.Pointer, e.Pointer) ? active : null;
        if (mode.Tracking != TerminalMouseTracking.AllMotion &&
            (mode.Tracking != TerminalMouseTracking.ButtonMotion || down is null)) return false;
        var cell = PointToCell(position);
        if (QueueMouseReport(owner, tab, mode.Revision, TerminalMouseAction.Motion,
                down?.Button ?? TerminalMouseButton.None, cell) && down is not null)
            _mouseDown = down with { Cell = cell };
        e.Handled = true;
        return true;
    }

    private bool TryReportMouseRelease(PointerReleasedEventArgs e)
    {
        if (_mouseDown is not { } down || !ReferenceEquals(down.Pointer, e.Pointer) ||
            !MatchesButton(down.Button, e.InitialPressMouseButton)) return false;
        _mouseDown = null;
        if (ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(null);
        if (DataContext is MainWindowViewModel owner && OwnsTerminalMouse(owner, down.Tab) &&
            down.Tab.ScreenBuffer.MouseReporting.Revision == down.Revision)
        {
            var position = e.GetPosition(this);
            var cell = ContainsPrintedWebPoint(position) ? PointToCell(position) : down.Cell;
            QueueMouseReport(owner, down.Tab, down.Revision, TerminalMouseAction.Release, down.Button, cell);
        }
        e.Handled = true;
        return true;
    }

    private static bool MatchesButton(TerminalMouseButton button, MouseButton native) => (button, native) switch
    {
        (TerminalMouseButton.Left, MouseButton.Left) => true,
        (TerminalMouseButton.Middle, MouseButton.Middle) => true,
        (TerminalMouseButton.Right, MouseButton.Right) => true,
        _ => false
    };
}
