using Avalonia;
using Avalonia.Controls;

namespace LiberCode.Controls;

internal sealed class InlineLinkButton(TextBlock label) : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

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
