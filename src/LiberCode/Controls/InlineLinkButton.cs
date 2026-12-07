using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace LiberCode.Controls;

internal sealed class InlineLinkButton(TextBlock label) : Button
{
    private static readonly TextDecorationCollection DashedUnderline =
    [
        new TextDecoration
        {
            Location = TextDecorationLocation.Underline,
            StrokeThickness = 1,
            StrokeThicknessUnit = TextDecorationUnit.Pixel,
            StrokeDashArray = [3, 2],
            StrokeLineCap = PenLineCap.Flat
        }
    ];

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsPointerOverProperty) return;

        // Inline controls are embedded in the formatted text layout. Decorate only
        // this button's label, not any content in its separate tooltip popup.
        if (IsPointerOver && this.GetVisualAncestors().OfType<Control>().Any(x => x.Classes.Contains("chatLinkSurface")))
            label.SetValue(TextBlock.TextDecorationsProperty, DashedUnderline);
        else
            label.ClearValue(TextBlock.TextDecorationsProperty);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (label.TextLayout.TextLines.Count > 0)
        {
            // The formatter aligns the embedded control to the label's actual text baseline.
            var height = double.IsNaN(Height) ? Math.Max(MinHeight, size.Height) : Height;
            TextBlock.SetBaselineOffset(this, (height - label.DesiredSize.Height) / 2 + label.TextLayout.TextLines[0].Baseline);
        }
        return size;
    }
}
