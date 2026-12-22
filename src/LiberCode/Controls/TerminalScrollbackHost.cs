using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>Native mouse scrollback over the canvas's existing right-side padding.</summary>
public sealed class TerminalScrollbackHost : Panel
{
    private readonly ScrollBar _bar = new()
    {
        Name = "TerminalScrollbackBar",
        Orientation = Orientation.Vertical,
        Width = 10,
        Margin = new Thickness(0, 10, 2, 10),
        HorizontalAlignment = HorizontalAlignment.Right,
        AllowAutoHide = false,
        Visibility = ScrollBarVisibility.Visible,
        Focusable = false,
        IsVisible = false,
        SmallChange = 1,
        ZIndex = 1
    };
    private TerminalCanvas? _canvas;
    private bool _mirroring;
    private IPointer? _gesturePointer;
    private TerminalTab? _gestureSession;

    public TerminalScrollbackHost()
    {
        AutomationProperties.SetName(_bar, UiText.T("终端历史滚动条"));
        Children.Add(_bar);
        _bar.ValueChanged += (_, _) =>
        {
            if (!_mirroring && _bar.IsEffectivelyVisible && double.IsFinite(_bar.Value) &&
                _canvas is { } canvas && (_gesturePointer is null || ReferenceEquals(_gestureSession, canvas.Session)))
                canvas.SetScrollbackFromBar((int)Math.Round(_bar.Value));
        };
        _bar.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_bar).Properties.IsLeftButtonPressed)
            {
                _gesturePointer = e.Pointer;
                _gestureSession = _canvas?.Session;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _bar.AddHandler(PointerReleasedEvent, (_, e) => EndGesture(e.Pointer), RoutingStrategies.Bubble, handledEventsToo: true);
        _bar.AddHandler(PointerCaptureLostEvent, (_, e) => EndGesture(e.Pointer), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _canvas = Children.OfType<TerminalCanvas>().SingleOrDefault();
        if (_canvas is { } canvas) canvas.ScrollbackViewportChanged += CanvasViewportChanged;
        MirrorCanvas();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_canvas is { } canvas) canvas.ScrollbackViewportChanged -= CanvasViewportChanged;
        _canvas = null;
        _gesturePointer = null;
        _gestureSession = null;
        MirrorCanvas();
        base.OnDetachedFromVisualTree(e);
    }

    private void EndGesture(IPointer pointer)
    {
        if (_gesturePointer != pointer) return;
        _gesturePointer = null;
        _gestureSession = null;
    }

    private void CanvasViewportChanged(object? sender, EventArgs e) => MirrorCanvas();

    private void MirrorCanvas()
    {
        var (history, offset, rows) = _canvas?.ScrollbackViewport() ?? (0, 0, 1);
        _mirroring = true;
        try
        {
            _bar.Maximum = history;
            _bar.ViewportSize = rows;
            _bar.LargeChange = rows;
            _bar.Value = history - offset;
            _bar.IsVisible = history > 0;
        }
        finally { _mirroring = false; }
    }
}
