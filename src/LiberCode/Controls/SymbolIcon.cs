using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace LiberCode.Controls;

/// <summary>Renders one unified cross-platform vector glyph across macOS, Windows, and Linux.</summary>
public sealed class SymbolIcon : Decorator
{
    public static readonly StyledProperty<string?> IconKeyProperty =
        AvaloniaProperty.Register<SymbolIcon, string?>(nameof(IconKey));

    public static readonly StyledProperty<IBrush?> StrokeProperty = Shape.StrokeProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<double> StrokeThicknessProperty = Shape.StrokeThicknessProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<PenLineCap> StrokeLineCapProperty = Shape.StrokeLineCapProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<PenLineJoin> StrokeJoinProperty = Shape.StrokeJoinProperty.AddOwner<SymbolIcon>();

    private readonly Path _outline = new()
    {
        Stretch = Stretch.Uniform,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
    };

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
            _outline.Data = key is not null && Application.Current?.TryFindResource(key, out var glyph) == true
                ? glyph as Geometry
                : null;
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
}
