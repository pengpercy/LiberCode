using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using LiberCode.Helpers;
using Path = Avalonia.Controls.Shapes.Path;

namespace LiberCode.Controls;

/// <summary>Uses the macOS system glyph in the same layout slot as the portable outline.</summary>
public sealed class SymbolIcon : Decorator
{
    public static readonly StyledProperty<string?> IconKeyProperty =
        AvaloniaProperty.Register<SymbolIcon, string?>(nameof(IconKey));

    public static readonly StyledProperty<IBrush?> StrokeProperty = Shape.StrokeProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<double> StrokeThicknessProperty = Shape.StrokeThicknessProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<PenLineCap> StrokeLineCapProperty = Shape.StrokeLineCapProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<PenLineJoin> StrokeJoinProperty = Shape.StrokeJoinProperty.AddOwner<SymbolIcon>();

    private readonly Path _outline = new() { Stretch = Stretch.Uniform };
    private IBrush? _symbolMask;

    static SymbolIcon() => AffectsRender<SymbolIcon>(StrokeProperty);

    public SymbolIcon() => Child = _outline;

    public string? IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public PenLineCap StrokeLineCap
    {
        get => GetValue(StrokeLineCapProperty);
        set => SetValue(StrokeLineCapProperty, value);
    }

    public PenLineJoin StrokeJoin
    {
        get => GetValue(StrokeJoinProperty);
        set => SetValue(StrokeJoinProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconKeyProperty)
        {
            var key = IconKey;
            _outline.Data = key is not null && Application.Current?.TryFindResource(key, out var fallback) == true
                ? fallback as Geometry
                : null;
            _symbolMask = OperatingSystem.IsMacOSVersionAtLeast(11) && key is not null
                ? MacSymbols.GetMask(key)
                : null;
            // Keep measuring the original outline where an icon has only one explicit dimension.
            _outline.Opacity = _symbolMask is null ? 1 : 0;
            InvalidateVisual();
        }
        else if (change.Property == StrokeProperty)
            _outline.Stroke = Stroke;
        else if (change.Property == StrokeThicknessProperty)
            _outline.StrokeThickness = StrokeThickness;
        else if (change.Property == StrokeLineCapProperty)
            _outline.StrokeLineCap = StrokeLineCap;
        else if (change.Property == StrokeJoinProperty)
            _outline.StrokeJoin = StrokeJoin;
    }

    public override void Render(DrawingContext context)
    {
        if (_symbolMask is null || Stroke is null || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var target = new Rect(Bounds.Size);
        using (context.PushOpacityMask(_symbolMask, target))
            context.DrawRectangle(Stroke, null, target);
    }
}
