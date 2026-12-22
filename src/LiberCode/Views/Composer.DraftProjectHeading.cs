using System.Globalization;
using Avalonia.Media;

namespace LiberCode.Views;

public partial class Composer
{
    private (string Text, Typeface Typeface, double Size, FlowDirection Direction, CultureInfo Culture)?
        _draftHeadingMeasure;
    private double _draftHeadingWidth;

    private void RefreshDraftProjectHeadingLayout(object? sender, EventArgs args)
    {
        var trigger = DraftProjectTrigger;
        var stacked = false;
        if (DraftHero.IsEffectivelyVisible && trigger.IsEffectivelyVisible &&
            trigger.Content is string { Length: > 0 } caption)
        {
            var available = DraftHero.Bounds.Width;
            if (available <= 0 || !double.IsFinite(available)) return;

            // The measure always uses the unchanged full caption and trigger
            // typography, independent of which content template is displayed.
            var measure = (Text: caption, Typeface: new Typeface(trigger.FontFamily, trigger.FontStyle,
                trigger.FontWeight, trigger.FontStretch), Size: trigger.FontSize,
                Direction: trigger.FlowDirection, Culture: CultureInfo.CurrentCulture);
            if (_draftHeadingMeasure is not { } measured || !measured.Equals(measure))
            {
                _draftHeadingMeasure = measure;
                _draftHeadingWidth = caption.Length > 4096 ? double.PositiveInfinity :
                    new FormattedText(caption, measure.Culture, measure.Direction, measure.Typeface,
                        measure.Size, Brushes.Black).WidthIncludingTrailingWhitespace;
            }

            var padding = trigger.Padding;
            var border = trigger.BorderThickness;
            stacked = Math.Ceiling(_draftHeadingWidth + padding.Left + padding.Right + border.Left + border.Right) > available;
        }

        if (trigger.Classes.Contains("stacked") != stacked) trigger.Classes.Set("stacked", stacked);
        if (CompactDraftProjectHeading.IsVisible != stacked) CompactDraftProjectHeading.IsVisible = stacked;
    }
}
