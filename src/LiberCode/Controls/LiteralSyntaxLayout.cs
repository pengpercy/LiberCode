using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

/// <summary>Foreground-only spans for an exact literal native selectable row.</summary>
internal static class LiteralSyntaxLayout
{
    internal static TextLayout WithForeground(SelectableTextBlock control, TextLayout ordinary, string text,
        IReadOnlyList<MarkdownCodeSpan> syntax)
    {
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
                if (finish <= start || MarkdownCodePresentation.SyntaxBrush(control.ActualThemeVariant, token.Tone) is not { } ink)
                    continue;
                overrides.Add(new ValueSpan<TextRunProperties>(start, finish - start,
                    new GenericTextRunProperties(properties.Typeface, properties.FontRenderingEmSize,
                        properties.TextDecorations, ink, properties.BackgroundBrush,
                        properties.BaselineAlignment, properties.CultureInfo, properties.FontFeatures)));
            }
            position = end;
        }
        if (overrides.Count == 0) return ordinary;

        var typeface = new Typeface(control.FontFamily, control.FontStyle, control.FontWeight, control.FontStretch, control.FontVariations);
        TextLayout? colored = null;
        try
        {
            colored = new TextLayout(text, typeface, control.FontSize, control.Foreground, control.TextAlignment, control.TextWrapping,
                control.TextTrimming, control.TextDecorations, control.FlowDirection, ordinary.MaxWidth, ordinary.MaxHeight,
                ordinary.LineHeight, ordinary.LetterSpacing, ordinary.MaxLines, control.FontFeatures, overrides, textRunCache: null);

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
