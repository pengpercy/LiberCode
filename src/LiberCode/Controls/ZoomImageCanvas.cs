using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace LiberCode.Controls;

/// <summary>
/// Full-bleed darkroom image canvas supporting trackpad pinch-to-zoom, wheel zoom,
/// cursor-anchored scaling, drag-to-pan, and 90-degree quarter-turn rotation.
/// </summary>
public sealed class ZoomImageCanvas : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<ZoomImageCanvas, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<bool> HandToolProperty =
        AvaloniaProperty.Register<ZoomImageCanvas, bool>(nameof(HandTool));

    private const double MinZoom = 0.05;
    private const double MaxZoom = 16.0;
    private const double WheelPanDips = 50;

    private double _zoom = 1.0;
    private Vector _offset;
    private int _quarterTurns;
    private bool _fit = true;
    private bool _spaceHeld;
    private Point? _dragFrom;
    private bool _sameImagePixels;

    static ZoomImageCanvas()
    {
        AffectsRender<ZoomImageCanvas>(SourceProperty);
        FocusableProperty.OverrideDefaultValue<ZoomImageCanvas>(true);
    }

    public ZoomImageCanvas()
    {
        ClipToBounds = true;
        PointerTouchPadGestureMagnify += OnMagnify;
    }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public bool HandTool
    {
        get => GetValue(HandToolProperty);
        set => SetValue(HandToolProperty, value);
    }

    public double Zoom => _zoom;
    public bool IsFit => _fit;
    public bool IsHandActive => HandTool || _spaceHeld;

    public event Action? ViewChanged;
    private IPointer? _inkPointer;
    internal DraftImageInk? Ink { get; private set; }
    internal bool EraseInk { get; set; }
    internal bool LabelInk { get; set; }
    internal event Action<Point>? InkLabelRequested;
    internal bool InkInputEnabled { get; set; }
    internal event Action? InkGestureFinished;

    internal void SetInk(DraftImageInk? value)
    {
        Ink?.Dispose();
        ReleaseInkCapture();
        Ink = value;
        EraseInk = LabelInk = false;
        InkInputEnabled = value is not null;
        InvalidateVisual();
    }

    internal bool UndoInkStroke()
    {
        if (!InkInputEnabled || Ink is not { } ink || !ink.UndoLastStroke()) return false;
        ReleaseInkCapture();
        InvalidateVisual();
        return true;
    }

    private void ReleaseInkCapture()
    {
        var pointer = _inkPointer;
        _inkPointer = null;
        if (pointer is not null && ReferenceEquals(pointer.Captured, this)) pointer.Capture(null);
    }

    internal void ReplaceAnnotatedSource(Bitmap replacement)
    {
        _sameImagePixels = Source?.PixelSize == replacement.PixelSize;
        try { Source = replacement; }
        finally { _sameImagePixels = false; }
    }

    private Point? InkPoint(Point position, bool clamp = false)
    {
        if (Source is not { } bitmap) return null;
        var delta = position - (Bounds.Center + _offset);
        var (x, y) = _quarterTurns switch
        {
            1 => (delta.Y, -delta.X),
            2 => (-delta.X, -delta.Y),
            3 => (-delta.Y, delta.X),
            _ => (delta.X, delta.Y)
        };
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        x = x / _zoom + width / 2.0;
        y = y / _zoom + height / 2.0;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        if (clamp) return new Point(Math.Clamp(x, 0, width - 0.001), Math.Clamp(y, 0, height - 0.001));
        return x >= 0 && y >= 0 && x < width && y < height ? new Point(x, y) : null;
    }

    private Size RotatedPixels => Source is not { } bmp
        ? default
        : _quarterTurns % 2 == 0
            ? new Size(bmp.PixelSize.Width, bmp.PixelSize.Height)
            : new Size(bmp.PixelSize.Height, bmp.PixelSize.Width);

    private double FitZoom
    {
        get
        {
            var px = RotatedPixels;
            if (px.Width <= 0 || px.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
                return 1.0;
            var availW = Math.Max(64, Bounds.Width - 48);
            var availH = Math.Max(64, Bounds.Height - 108);
            return Math.Min(1.0, Math.Min(availW / px.Width, availH / px.Height));
        }
    }

    private bool CanPan
    {
        get
        {
            var px = RotatedPixels;
            return px.Width * _zoom > Bounds.Width + 1 || px.Height * _zoom > Bounds.Height + 1;
        }
    }

    public void SetSpaceHeld(bool held)
    {
        if (_spaceHeld == held) return;
        _spaceHeld = held;
        UpdateCursor();
    }

    public void FitToView()
    {
        _fit = true;
        _zoom = FitZoom;
        _offset = default;
        Changed();
    }

    public void ActualSize() => SetZoom(1.0, Bounds.Center);

    public void ToggleFitAndActual()
    {
        if (_fit && Math.Abs(FitZoom - 1.0) > 0.02)
            ActualSize();
        else
            FitToView();
    }

    public void ZoomBy(double factor) => SetZoom(_zoom * factor, Bounds.Center);

    public void Rotate(int quarterTurns)
    {
        _quarterTurns = ((_quarterTurns + quarterTurns) % 4 + 4) % 4;
        if (_fit) _zoom = FitZoom;
        _offset = default;
        ClampOffset();
        Changed();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty && !_sameImagePixels)
        {
            _quarterTurns = 0;
            FitToView();
        }
        else if (change.Property == BoundsProperty)
        {
            if (_fit) _zoom = FitZoom;
            ClampOffset();
            Changed();
        }
        else if (change.Property == HandToolProperty)
        {
            UpdateCursor();
        }
    }

    private void SetZoom(double zoom, Point anchor)
    {
        if (Source is null) return;
        zoom = Math.Clamp(zoom, Math.Min(MinZoom, FitZoom), MaxZoom);
        var fromCentre = anchor - Bounds.Center;
        if (_zoom > 0)
            _offset = fromCentre - (fromCentre - _offset) * (zoom / _zoom);
        _zoom = zoom;
        _fit = false;
        ClampOffset();
        Changed();
    }

    private void ClampOffset()
    {
        var px = RotatedPixels;
        var w = px.Width * _zoom;
        var h = px.Height * _zoom;
        var maxX = Math.Max(0, (w - Bounds.Width) / 2);
        var maxY = Math.Max(0, (h - Bounds.Height) / 2);
        _offset = new Vector(Math.Clamp(_offset.X, -maxX, maxX), Math.Clamp(_offset.Y, -maxY, maxY));
    }

    private void Changed()
    {
        UpdateCursor();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private void UpdateCursor()
    {
        if (_dragFrom is not null)
        {
            Cursor = ChatImageInteraction.GrabbingHandCursor;
            return;
        }
        Cursor = IsHandActive ? ChatImageInteraction.GrabHandCursor : Cursor.Default;
    }

    private Matrix TransformFor(Bitmap bitmap)
    {
        var centre = Bounds.Center + _offset;
        return Matrix.CreateTranslation(-bitmap.PixelSize.Width / 2.0, -bitmap.PixelSize.Height / 2.0)
               * Matrix.CreateScale(_zoom, _zoom)
               * Matrix.CreateRotation(_quarterTurns * Math.PI / 2)
               * Matrix.CreateTranslation(centre.X, centre.Y);
    }

    public override void Render(DrawingContext context)
    {
        // Fill transparent hit-test area across the entire canvas so trackpad pinch & pointer events always land here.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));

        if (Source is not { } bitmap) return;
        var transform = TransformFor(bitmap);
        var mode = _zoom < 1.0 ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None;
        using (context.PushTransform(transform))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = mode }))
        using (context.PushClip(new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height)))
        {
            context.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height));
            Ink?.Draw(context);
        }
    }

    private void OnMagnify(object? sender, PointerDeltaEventArgs e)
    {
        var delta = Math.Abs(e.Delta.X) >= Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        if (Math.Abs(delta) < 0.0001) return;
        SetZoom(_zoom * Math.Clamp(1.0 + delta, 0.5, 2.0), e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var delta = e.Delta;
        if (Math.Abs(delta.Y) >= Math.Abs(delta.X))
        {
            if (Math.Abs(delta.Y) < 0.001) return;
            SetZoom(_zoom * Math.Pow(1.0015, delta.Y * 100), e.GetPosition(this));
            e.Handled = true;
            return;
        }
        if (CanPan && Math.Abs(delta.X) > 0.001)
        {
            _offset += new Vector(delta.X * WheelPanDips, 0);
            ClampOffset();
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Ink is { } ink)
        {
            e.Handled = true;
            if (!InkInputEnabled || _inkPointer is not null ||
                e.Pointer.Type == PointerType.Mouse &&
                e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                InkPoint(e.GetPosition(this)) is not { } point) return;
            if (LabelInk) InkLabelRequested?.Invoke(point);
            else if (EraseInk)
            {
                ink.Erase(point, Math.Clamp(6 / _zoom, 3, 12));
                InkGestureFinished?.Invoke();
            }
            else
            {
                ink.Start(point);
                if (ink.IsDrawing)
                {
                    _inkPointer = e.Pointer;
                    e.Pointer.Capture(this);
                }
            }
            InvalidateVisual();
            return;
        }
        Focus();
        if (e.ClickCount == 2)
        {
            if (_fit && Math.Abs(FitZoom - 1.0) > 0.02)
                SetZoom(1.0, e.GetPosition(this));
            else
                FitToView();
            e.Handled = true;
            return;
        }
        if (IsHandActive || CanPan)
        {
            _dragFrom = e.GetPosition(this);
            UpdateCursor();
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Ink is { IsDrawing: true } ink && ReferenceEquals(_inkPointer, e.Pointer) && e.Pointer.Captured == this && InkPoint(e.GetPosition(this), clamp: true) is { } point)
        {
            ink.Move(point);
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if (_dragFrom is not { } from) return;
        var current = e.GetPosition(this);
        _offset += current - from;
        _dragFrom = current;
        _fit = false;
        ClampOffset();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (Ink is { IsDrawing: true } ink && ReferenceEquals(_inkPointer, e.Pointer) && e.Pointer.Captured == this && e.InitialPressMouseButton == MouseButton.Left)
        {
            if (InkPoint(e.GetPosition(this), clamp: true) is { } point) ink.Move(point);
            ink.End();
            ReleaseInkCapture();
            InvalidateVisual();
            InkGestureFinished?.Invoke();
            e.Handled = true;
            return;
        }
        if (_dragFrom is null) return;
        _dragFrom = null;
        e.Pointer.Capture(null);
        UpdateCursor();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (ReferenceEquals(_inkPointer, e.Pointer))
        {
            _inkPointer = null;
            if (Ink is { IsDrawing: true } ink)
            {
                ink.End();
                InkGestureFinished?.Invoke();
            }
        }
        if (_dragFrom is null) return;
        _dragFrom = null;
        UpdateCursor();
    }
}
