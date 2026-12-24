using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public sealed partial class FindTextBlock
{
    // These are only foreground spans for the exact current numbered row.
    // Text, selection offsets and the native layout's geometry remain the
    // ordinary source representation, not a second set of selectable inlines.
    private object? _sourceSyntaxRow;
    private string? _sourceSyntaxText;
    private IReadOnlyList<MarkdownCodeSpan>? _sourceSyntaxSpans;
    private bool _sourceSyntaxThemeSubscribed;

    internal void SetSourceSyntax(object? row, string? text, IReadOnlyList<MarkdownCodeSpan>? spans)
    {
        if (!IsSourceLine || !ReferenceEquals(DataContext, row) || Text != text || spans is not { Count: > 0 })
        {
            row = null;
            text = null;
            spans = null;
        }
        if (ReferenceEquals(row, _sourceSyntaxRow) && text == _sourceSyntaxText &&
            ReferenceEquals(spans, _sourceSyntaxSpans)) return;

        _sourceSyntaxRow = row;
        _sourceSyntaxText = text;
        _sourceSyntaxSpans = spans;
        if (!_sourceSyntaxThemeSubscribed && spans is not null)
        {
            _sourceSyntaxThemeSubscribed = true;
            ActualThemeVariantChanged += (_, _) =>
            {
                if (_sourceSyntaxSpans is not null) InvalidateTextLayout();
            };
        }
        InvalidateTextLayout();
    }

    private void RetireSourceSyntaxIfChanged()
    {
        if (_sourceSyntaxRow is not null &&
            (!ReferenceEquals(DataContext, _sourceSyntaxRow) || Text != _sourceSyntaxText))
            SetSourceSyntax(null, null, null);
    }

    protected override TextLayout CreateTextLayout(string? text)
    {
        var ordinary = base.CreateTextLayout(text);
        if (!IsSourceLine || _sourceSyntaxSpans is not { Count: > 0 } syntax ||
            _sourceSyntaxRow is null || !ReferenceEquals(DataContext, _sourceSyntaxRow) ||
            text is null || text != _sourceSyntaxText || text.Length is 0 or > 2048 ||
            SelectionStart != SelectionEnd)
            return ordinary;

        // Restrict styling to logical run order and borrow every original run
        // typography property. The native shaper is free to decline a color
        // boundary (for example through a ligature or a reordered bidi run).
        var runs = ordinary.TextLines.SelectMany(line => line.TextRuns).Where(run => run.Text.Length > 0).ToArray();
        if (!string.Equals(string.Concat(runs.Select(run => run.Text.ToString())), text, StringComparison.Ordinal))
            return ordinary;

        var overrides = new List<ValueSpan<TextRunProperties>>();
        var position = 0;
        foreach (var run in runs)
        {
            if (run.Properties is not { } properties) return ordinary;
            var end = position + run.Text.Length;
            foreach (var token in syntax)
            {
                var start = Math.Max(position, token.Start);
                var finish = Math.Min(end, token.Start + token.Length);
                if (finish <= start || MarkdownCodePresentation.SyntaxBrush(ActualThemeVariant, token.Tone) is not { } ink)
                    continue;
                overrides.Add(new ValueSpan<TextRunProperties>(start, finish - start,
                    new GenericTextRunProperties(properties.Typeface, properties.FontRenderingEmSize,
                        properties.TextDecorations, ink, properties.BackgroundBrush,
                        properties.BaselineAlignment, properties.CultureInfo, properties.FontFeatures)));
            }
            position = end;
        }
        if (overrides.Count == 0) return ordinary;

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch, FontVariations);
        TextLayout? colored = null;
        try
        {
            colored = new TextLayout(text, typeface, FontSize, Foreground, TextAlignment, TextWrapping,
                TextTrimming, TextDecorations, FlowDirection, ordinary.MaxWidth, ordinary.MaxHeight,
                ordinary.LineHeight, ordinary.LetterSpacing, ordinary.MaxLines, FontFeatures, overrides, textRunCache: null);

            // A presentation enhancement must never shift native selection, Find,
            // wrapping, source-line review, or the outer reading anchor. Preserve
            // the original native layout if even a caret boundary differs.
            if (SameSourceSyntaxGeometry(ordinary, colored, text.Length))
            {
                ordinary.Dispose();
                var result = colored;
                colored = null;
                return result;
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Optional coloring must never make an otherwise readable file fail.
        }
        finally { colored?.Dispose(); }
        return ordinary;
    }

    private static bool SameSourceSyntaxGeometry(TextLayout plain, TextLayout colored, int length)
    {
        const double tolerance = .05;
        static bool Near(double a, double b) => double.IsFinite(a) && double.IsFinite(b) && Math.Abs(a - b) <= tolerance;

        if (!Near(plain.Height, colored.Height) || !Near(plain.WidthIncludingTrailingWhitespace, colored.WidthIncludingTrailingWhitespace) ||
            !Near(plain.Baseline, colored.Baseline) || plain.TextLines.Count != colored.TextLines.Count) return false;
        for (var i = 0; i < plain.TextLines.Count; i++)
        {
            var a = plain.TextLines[i];
            var b = colored.TextLines[i];
            if (a.FirstTextSourceIndex != b.FirstTextSourceIndex || a.Length != b.Length ||
                !Near(a.Height, b.Height) || !Near(a.WidthIncludingTrailingWhitespace, b.WidthIncludingTrailingWhitespace))
                return false;
        }
        for (var offset = 0; offset <= length; offset++)
        {
            var a = plain.HitTestTextPosition(offset);
            var b = colored.HitTestTextPosition(offset);
            if (!Near(a.X, b.X) || !Near(a.Y, b.Y) || !Near(a.Width, b.Width) || !Near(a.Height, b.Height)) return false;
        }
        return true;
    }
}
