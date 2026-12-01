using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class ProjectBadge : Decorator
{
    public static readonly StyledProperty<ProjectIconAppearance?> AppearanceProperty =
        AvaloniaProperty.Register<ProjectBadge, ProjectIconAppearance?>(nameof(Appearance));

    public ProjectBadge()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => RefreshIcon();
    }

    public ProjectIconAppearance? Appearance
    {
        get => GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AppearanceProperty)
            RefreshIcon();
    }

    private SolidColorBrush IconBrush()
    {
        var palette = ProjectIconPalette.Colors;
        var color = palette.FirstOrDefault(color => color.Name == Appearance?.Color);
        if (color.Name is null)
            color = palette.First(color => color.Name == "blue");
        return new SolidColorBrush(Color.FromUInt32(ActualThemeVariant == ThemeVariant.Dark ? color.Dark : color.Light));
    }

    private void RefreshIcon()
    {
        Child = Appearance switch
        {
            { Kind: ProjectIconKind.Symbol } icon => new SymbolIcon
            {
                IconKey = icon.Value, Stroke = IconBrush(), StrokeThickness = 1.5,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round
            },
            { Kind: ProjectIconKind.Image, Image: { } bitmap } => new Image { Source = bitmap, Stretch = Stretch.Uniform },
            _ => null
        };
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Appearance is not { Kind: ProjectIconKind.Monogram or ProjectIconKind.Emoji } icon ||
            Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var size = Math.Min(Bounds.Width, Bounds.Height);
        var isMonogram = icon.Kind == ProjectIconKind.Monogram;
        var brush = IconBrush();
        if (isMonogram)
        {
            var tile = new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);
            context.DrawRectangle(new SolidColorBrush(brush.Color, 0.14), null, tile, size / 4, size / 4);
        }

        var typeface = isMonogram ? new Typeface(FontFamily.Default, weight: FontWeight.Bold) : Typeface.Default;
        var text = new FormattedText(icon.Value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            typeface, size * (isMonogram ? 0.55 : 0.78), brush);
        var x = (Bounds.Width - text.Width) / 2;
        var y = (Bounds.Height - text.Height) / 2;
        context.DrawText(text, new Point(x, y));
    }
}
