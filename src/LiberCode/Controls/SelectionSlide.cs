using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Helpers;

namespace LiberCode.Controls;

public sealed class SelectionSlide : Decorator
{
    public static readonly StyledProperty<IBrush?> HighlightBrushProperty =
        AvaloniaProperty.Register<SelectionSlide, IBrush?>(nameof(HighlightBrush));

    public double DurationMilliseconds { get; set; } = 225;
    private Control? _target;
    private Rect? _destination;
    private Rect _position;
    private bool _hasLayout;
    private double _opacity = 1;
    private int _animation;

    static SelectionSlide() => AffectsRender<SelectionSlide>(HighlightBrushProperty);

    public SelectionSlide()
    {
        AddHandler(ToggleButton.IsCheckedChangedEvent, (_, _) => InvalidateArrange(),
            RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public IBrush? HighlightBrush
    {
        get => GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    // A rebuilt list should start on its selection rather than slide from stale geometry.
    public void ResetSelectionLayout()
    {
        _hasLayout = false;
        _destination = null;
        Stop();
        InvalidateArrange();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LayoutUpdated += UpdateSelection;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= UpdateSelection;
        _hasLayout = false;
        _destination = null;
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateSelection(object? sender, EventArgs e)
    {
        var visible = IsEffectivelyVisible && Bounds.Width > 0 && Bounds.Height > 0;
        var hadLayout = _hasLayout;
        _hasLayout = visible;
        var selected = visible
            ? this.GetVisualDescendants().OfType<Control>().Where(IsSelectedOption).Take(2).ToArray()
            : [];
        if (selected.Length != 1 || selected[0].TranslatePoint(default, this) is not { } origin ||
            selected[0].Bounds.Height <= 0)
        {
            _destination = null;
            Stop();
            return;
        }

        var option = selected[0];
        var destination = new Rect(origin, option.Bounds.Size);
        var previous = _destination;
        _destination = destination;
        if (previous == destination)
        {
            if (_target is not null)
                SetTarget(option);
            return;
        }
        if (!hadLayout || previous?.Position == destination.Position || DesktopWindowChrome.PrefersReducedMotion() ||
            TopLevel.GetTopLevel(this) is not { } root)
        {
            Stop();
            return;
        }

        // Refreshing the picker can replace its buttons. The previous rectangle stays valid.
        var from = _target is not null ? _position : previous ?? destination.Translate(new Vector(0, -8));
        var startOpacity = _target is not null ? _opacity : previous is null ? 0 : 1;
        var animation = ++_animation;
        var duration = Math.Max(1, DurationMilliseconds);
        TimeSpan? start = null;
        _position = from;
        _opacity = startOpacity;
        SetTarget(option);
        InvalidateVisual();
        root.RequestAnimationFrame(Advance);

        void Advance(TimeSpan time)
        {
            if (animation != _animation) return;
            if (!IsEffectivelyVisible)
            {
                _destination = null;
                _hasLayout = false;
                Stop();
                return;
            }
            start ??= time;
            var fraction = (time - start.Value).TotalMilliseconds / duration;
            if (fraction >= 1)
            {
                Stop();
                return;
            }

            var eased = 1 - Math.Pow(1 - fraction, 3);
            double Move(double a, double b) => a + (b - a) * eased;
            _position = new Rect(Move(from.X, destination.X), Move(from.Y, destination.Y),
                Move(from.Width, destination.Width), Move(from.Height, destination.Height));
            _opacity = Move(startOpacity, 1);
            InvalidateVisual();
            root.RequestAnimationFrame(Advance);
        }
    }

    private static bool IsSelectedOption(Control option) =>
        option is Button or Border && option.Classes.Contains("slideOption") &&
        (option is RadioButton radio ? radio.IsChecked == true : option.Classes.Contains("selected"));

    private void SetTarget(Control? target)
    {
        if (_target == target) return;
        _target?.Classes.Set("selectionSlideTarget", false);
        _target = target;
        _target?.Classes.Set("selectionSlideTarget", true);
    }

    private void Stop()
    {
        if (_target is null) return;
        _animation++;
        SetTarget(null);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_target is not null && HighlightBrush is { } brush)
        {
            using var opacity = context.PushOpacity(_opacity);
            var radius = _target is Border border ? border.CornerRadius.TopLeft : 6;
            context.DrawRectangle(brush, null, _position, radius, radius);
        }
    }
}
