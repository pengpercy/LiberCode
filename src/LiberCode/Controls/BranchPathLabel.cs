using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace LiberCode.Controls;

/// <summary>Keeps a short final branch path component readable without changing the actual ref.</summary>
public sealed class BranchPathLabel : TextBlock
{
    public static readonly StyledProperty<string?> FullTextProperty =
        AvaloniaProperty.Register<BranchPathLabel, string?>(nameof(FullText));
    private const string Ellipsis = "…";

    static BranchPathLabel() => AffectsMeasure<BranchPathLabel>(FullTextProperty);
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public string? FullText
    {
        get => GetValue(FullTextProperty);
        set => SetValue(FullTextProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var value = FullText ?? "";
        var display = FitShortTail(value, availableSize.Width);
        if (!string.Equals(Text, display, StringComparison.Ordinal))
            SetCurrentValue(TextProperty, display);
        return base.MeasureOverride(availableSize);
    }

    private string FitShortTail(string value, double availableWidth)
    {
        var slash = value.LastIndexOf('/');
        if (!double.IsFinite(availableWidth) || availableWidth <= 0 || slash < 4 || slash == value.Length - 1)
            return value;

        var tail = value[(slash + 1)..];
        if (StringInfo.ParseCombiningCharacters(tail).Length > 16)
            return value; // Ordinary end trimming is the fallback for a long component.

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        if (Width(value) <= availableWidth) return value;
        var ending = Ellipsis + tail;
        if (Width(ending) > availableWidth) return value;

        // Search only at complete text elements: never split emoji, combining
        // marks or a surrogate pair to make an extra glyph fit.
        var starts = StringInfo.ParseCombiningCharacters(value[..(slash + 1)]);
        var fits = 0;
        var overflows = starts.Length + 1;
        while (overflows - fits > 1)
        {
            var candidate = (fits + overflows) / 2;
            if (Width(Prefix(candidate) + ending) <= availableWidth)
                fits = candidate;
            else
                overflows = candidate;
        }
        return Prefix(fits) + ending;

        string Prefix(int count) => value[..(count >= starts.Length ? slash + 1 : starts[count])];

        double Width(string text) => new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection,
            typeface, FontSize, Foreground ?? Brushes.Black).WidthIncludingTrailingWhitespace;
    }
}
