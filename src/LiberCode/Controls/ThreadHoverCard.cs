using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace LiberCode.Controls;

internal static class ThreadHoverCard
{
    internal static void Attach(Control anchor, Control content, double width, PlacementMode placement)
    {
        var frame = new Border
        {
            Width = width,
            Padding = new Thickness(12, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            BoxShadow = BoxShadows.Parse("0 6 17 0 #36000000"),
            Child = content
        };
        frame[!Border.BackgroundProperty] = new DynamicResourceExtension("SurfaceCardBrush");
        frame[!Border.BorderBrushProperty] = new DynamicResourceExtension("ToolTipBorderBrush");
        ToolTip.SetTip(anchor, new ToolTip
        {
            Content = frame,
            Padding = default,
            Background = Brushes.Transparent,
            BorderThickness = default,
            CornerRadius = default
        });
        ToolTip.SetShowDelay(anchor, 600);
        ToolTip.SetPlacement(anchor, placement);
    }
}
