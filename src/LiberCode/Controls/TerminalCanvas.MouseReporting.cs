using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class TerminalCanvas
{
    private sealed record MouseDown(IPointer Pointer, TerminalMouseButton Button, TerminalTab Tab, long Revision,
        (int Row, int Col) Coordinates, TerminalMousePixelGeometry? Pixels);
    private MouseDown? _mouseDown;
    private int _mouseReportsPending;
    private Window? _pixelMouseScalingOwner;

    // Only admitted pixel reports own this cancellable canvas visit. The
    // token remains live while the transport waits on its actual write gate.
    // An inactive shared pane has no visit and cannot retire another pane.
    private sealed class PixelMouseVisit(Window window, Visual[] ancestors, TerminalMousePixelGeometry geometry)
    {
        public Window Window { get; } = window;
        public Visual[] Ancestors { get; } = ancestors;
        public TerminalMousePixelGeometry Geometry { get; } = geometry;
        public CancellationTokenSource Cancellation { get; } = new();
        public int Pending { get; set; }
        public bool Held { get; set; }
        public bool Canceling { get; set; }
    }
    private PixelMouseVisit? _pixelMouseVisit;

    private PixelMouseVisit CapturePixelMouseVisit(TerminalMousePixelGeometry geometry)
    {
        if (_pixelMouseVisit is { } current && current.Geometry == geometry) return current;
        RetirePixelMouseVisit();
        var window = (Window)TopLevel.GetTopLevel(this)!;
        var ancestors = this.GetVisualAncestors().Prepend(this).Distinct().ToArray();
        var visit = new PixelMouseVisit(window, ancestors, geometry);
        _pixelMouseVisit = visit;
        foreach (var ancestor in ancestors) ancestor.PropertyChanged += OnPixelMouseVisibilityChanged;
        window.Deactivated += OnPixelMouseDeactivated;
        return visit;
    }

    private void OnPixelMouseVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == Visual.IsVisibleProperty && sender is Visual visual &&
            _pixelMouseVisit is { } visit && visit.Ancestors.Any(owner => ReferenceEquals(owner, visual)))
            RetireTerminalMouse();
    }

    private void OnPixelMouseDeactivated(object? sender, EventArgs args)
    {
        if (_pixelMouseVisit is { } visit && ReferenceEquals(sender, visit.Window)) RetireTerminalMouse();
    }

    private void RetirePixelMouseVisit()
    {
        if (_pixelMouseVisit is not { } visit) return;
        _pixelMouseVisit = null;
        foreach (var ancestor in visit.Ancestors) ancestor.PropertyChanged -= OnPixelMouseVisibilityChanged;
        visit.Window.Deactivated -= OnPixelMouseDeactivated;
        if (visit.Pending == 0) visit.Cancellation.Dispose();
        else
        {
            visit.Canceling = true;
            try { visit.Cancellation.Cancel(); }
            finally
            {
                visit.Canceling = false;
                if (visit.Pending == 0) visit.Cancellation.Dispose();
            }
        }
    }

    private void ReleasePixelMouseVisit(PixelMouseVisit visit)
    {
        if (--visit.Pending != 0) return;
        // This may be an older canceled visit; do not alter its replacement.
        if (ReferenceEquals(_pixelMouseVisit, visit))
        {
            if (!visit.Held) RetirePixelMouseVisit();
        }
        else if (!visit.Canceling) visit.Cancellation.Dispose();
    }

    private void AttachPixelMouseScaling()
    {
        if (OperatingSystem.IsLinux() && TopLevel.GetTopLevel(this) is Window window)
        {
            _pixelMouseScalingOwner = window;
            window.ScalingChanged += OnPixelMouseScalingChanged;
        }
    }

    private void DetachPixelMouseScaling()
    {
        if (_pixelMouseScalingOwner is not { } window) return;
        window.ScalingChanged -= OnPixelMouseScalingChanged;
        _pixelMouseScalingOwner = null;
    }

    private void OnPixelMouseScalingChanged(object? sender, EventArgs args) => RetirePixelMouseGeometry();

    private bool OwnsTerminalMouse(MainWindowViewModel owner, TerminalTab tab) =>
        ReferenceEquals(DataContext, owner) && ReferenceEquals(_boundSession, tab) && ReferenceEquals(Session, tab) &&
        IsFocused && IsEffectivelyVisible && _scrollOffset == 0 && ContextMenu?.IsOpen != true &&
        TopLevel.GetTopLevel(this) is Window { IsActive: true, IsVisible: true } && owner.OwnsLocalTerminalMouse(tab);

    private void RetireTerminalMouse()
    {
        RetirePixelMouseVisit();
        var previous = _mouseDown;
        _mouseDown = null;
        if (previous is not null && ReferenceEquals(previous.Pointer.Captured, this)) previous.Pointer.Capture(null);
        _boundSession?.ScreenBuffer.ResetMouseReportHistory();
    }

    private TerminalMousePixelGeometry? CurrentMousePixelGeometry()
    {
        if (!OperatingSystem.IsLinux() || TopLevel.GetTopLevel(this) is not Window top || !ReferenceEquals(top, _pixelMouseScalingOwner) ||
            top.RenderScaling is not (> 0 and <= 4) || _cellWidth is not (> 0 and <= 64) ||
            _cellHeight is not (> 0 and <= 64)) return null;
        var usableW = Bounds.Width - PaddingX * 2;
        var usableH = Bounds.Height - PaddingY * 2;
        if (usableW is not (>= 40 and <= 8192) || usableH is not (>= 20 and <= 8192)) return null;
        var columns = Math.Clamp((int)(usableW / _cellWidth), 20, 240);
        var rows = Math.Clamp((int)(usableH / _cellHeight), 5, 120);
        var scale = top.RenderScaling;
        var w = _cellWidth * scale;
        var h = _cellHeight * scale;
        return new(columns, rows, w, h, Math.Min(usableW * scale, columns * w),
            Math.Min(usableH * scale, rows * h));
    }

    private bool TryMouseCoordinates(Point point, TerminalMouseReporting mode,
        out (int Row, int Col) coordinates, out TerminalMousePixelGeometry? pixels)
    {
        coordinates = default;
        pixels = null;
        if (!ContainsPrintedWebPoint(point)) return false;
        if (mode.Encoding != TerminalMouseEncoding.SgrPixels)
        {
            coordinates = PointToCell(point);
            return true;
        }
        if (CurrentMousePixelGeometry() is not { } geometry || TopLevel.GetTopLevel(this) is not { } top)
            return false;
        var x = (point.X - PaddingX) * top.RenderScaling;
        var y = (point.Y - PaddingY) * top.RenderScaling;
        if (!(x >= 0 && x < geometry.Width && y >= 0 && y < geometry.Height)) return false;
        coordinates = ((int)y, (int)x);
        pixels = geometry;
        return true;
    }

    private void RetirePixelMouseGeometry()
    {
        // A hidden idle peer does not own this cancellation or the current
        // packet's geometry. Grid resize retains its independent core revision.
        if (_pixelMouseVisit is not null || _mouseDown?.Pixels is not null) RetireTerminalMouse();
    }

    private bool QueueMouseReport(MainWindowViewModel owner, TerminalTab tab, long revision,
        TerminalMouseAction action, TerminalMouseButton button, (int Row, int Col) cell, TerminalMousePixelGeometry? pixels)
    {
        if (_mouseReportsPending >= (action == TerminalMouseAction.Motion ? 28 : 32)) return false;
        if (tab.ScreenBuffer.EncodeMouseReport(action, button, cell.Row, cell.Col, expectedRevision: revision, pixels: pixels) is not { } packet)
            return false;
        var visit = _terminalAttachmentVisit;
        var pixelVisit = pixels is { } geometry ? CapturePixelMouseVisit(geometry) : null;
        if (pixelVisit is not null)
        {
            ++pixelVisit.Pending;
            if (action == TerminalMouseAction.Press) pixelVisit.Held = true;
        }
        ++_mouseReportsPending;
        _ = Write();
        return true;

        async Task Write()
        {
            try
            {
                await _inputAttachment.Enqueue(async (attachment, token) =>
                {
                    using var linked = pixelVisit is null ? null :
                        CancellationTokenSource.CreateLinkedTokenSource(token, pixelVisit.Cancellation.Token);
                    var writeToken = linked?.Token ?? token;
                    Task? sent = null;
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (!writeToken.IsCancellationRequested && _inputAttachment.IsCurrent(attachment) &&
                            visit == _terminalAttachmentVisit && OwnsTerminalMouse(owner, tab) &&
                            tab.ScreenBuffer.MouseReporting.Revision == revision &&
                            (pixelVisit is null || ReferenceEquals(_pixelMouseVisit, pixelVisit) &&
                                pixels == CurrentMousePixelGeometry()))
                            sent = tab.SendOwnedMouseReportAsync(packet, revision, writeToken, pixels);
                    });
                    if (sent is not null) await sent;
                });
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
            finally
            {
                --_mouseReportsPending;
                if (pixelVisit is not null) ReleasePixelMouseVisit(pixelVisit);
            }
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
        var mode = tab.ScreenBuffer.MouseReporting;
        if (!TryMouseCoordinates(position, mode, out var cell, out var pixels) ||
            !QueueMouseReport(owner, tab, mode.Revision, TerminalMouseAction.Press, button, cell, pixels)) return false;
        _mouseDown = new(e.Pointer, button, tab, mode.Revision, cell, pixels);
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
        if (!TryMouseCoordinates(position, mode, out var cell, out var pixels) ||
            down is not null && down.Pixels != pixels) return false;
        if (QueueMouseReport(owner, tab, mode.Revision, TerminalMouseAction.Motion,
                down?.Button ?? TerminalMouseButton.None, cell, pixels) && down is not null)
            _mouseDown = down with { Coordinates = cell };
        e.Handled = true;
        return true;
    }

    private bool TryReportMouseRelease(PointerReleasedEventArgs e)
    {
        if (_mouseDown is not { } down || !ReferenceEquals(down.Pointer, e.Pointer) ||
            !MatchesButton(down.Button, e.InitialPressMouseButton)) return false;
        // Capture loss can synchronously invoke routed observers. An old
        // release must neither acquire nor finish a replacement pixel visit.
        var releasedPixelVisit = down.Pixels is null ? null : _pixelMouseVisit;
        _mouseDown = null;
        if (ReferenceEquals(e.Pointer.Captured, this)) e.Pointer.Capture(null);
        if (DataContext is MainWindowViewModel owner && OwnsTerminalMouse(owner, down.Tab) &&
            down.Tab.ScreenBuffer.MouseReporting.Revision == down.Revision)
        {
            var position = e.GetPosition(this);
            // Outside-grid release retains the last admitted pointer coordinates,
            // but never reuses pixel coordinates belonging to an altered viewport.
            if (down.Pixels is null || releasedPixelVisit is not null &&
                ReferenceEquals(_pixelMouseVisit, releasedPixelVisit) && down.Pixels == CurrentMousePixelGeometry())
            {
                var cell = down.Coordinates;
                if (TryMouseCoordinates(position, down.Tab.ScreenBuffer.MouseReporting, out var fresh, out var pixels) &&
                    pixels == down.Pixels) cell = fresh;
                QueueMouseReport(owner, down.Tab, down.Revision, TerminalMouseAction.Release, down.Button, cell, down.Pixels);
            }
        }
        if (releasedPixelVisit is not null && ReferenceEquals(_pixelMouseVisit, releasedPixelVisit))
        {
            releasedPixelVisit.Held = false;
            if (releasedPixelVisit.Pending == 0) RetirePixelMouseVisit();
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
