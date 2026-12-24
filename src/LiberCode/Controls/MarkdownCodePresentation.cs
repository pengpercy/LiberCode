using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

internal static class MarkdownCodePresentation
{
    private static readonly IBrush?[] Dark = Palette(0xff7b72, 0x79c0ff, 0xa5d6ff, 0xffa657, 0x9da7b1, 0xd2a8ff, 0xff7b72, 0x7ee787, 0xff938a);
    private static readonly IBrush?[] Light = Palette(0xa40e26, 0x0550ae, 0x0a3069, 0x953800, 0x57606a, 0x6639ba, 0xa40e26, 0x116329, 0xa40e26);

    internal static void ApplySyntax(FindTextBlock text, string language, string code,
        MarkdownCodeHighlight.TypeScriptDocument? stream = null)
    {
        var spans = stream?.Update(code) ?? MarkdownCodeHighlight.Tokenize(language, code);
        text.StreamedTypeScriptHighlightWork = stream?.LastWork;
        if (spans.Count == 0)
        {
            text.Text = code;
            return;
        }

        var collection = new InlineCollection();
        var colored = new List<(Run Run, MarkdownCodeTone Tone)>(spans.Count);
        var previous = 0;
        foreach (var span in spans)
        {
            if (span.Start > previous) collection.Add(new Run(code[previous..span.Start]));
            var run = new Run(code.Substring(span.Start, span.Length));
            collection.Add(run);
            colored.Add((run, span.Tone));
            previous = span.Start + span.Length;
        }
        if (previous < code.Length) collection.Add(new Run(code[previous..]));
        text.Inlines = collection;
        text.ActualThemeVariantChanged += (_, _) => Refresh();
        Refresh();

        // Keep the same inlines, text offsets and selection when the theme changes.
        void Refresh()
        {
            var palette = text.ActualThemeVariant == ThemeVariant.Dark ? Dark : Light;
            foreach (var (run, tone) in colored) run.Foreground = palette[(int)tone];
        }
    }

    internal static IBrush? SyntaxBrush(ThemeVariant? theme, MarkdownCodeTone tone) =>
        (theme == ThemeVariant.Dark ? Dark : Light)[(int)tone];

    private static IBrush?[] Palette(params uint[] colors) =>
        [null, .. colors.Select(color => new SolidColorBrush(Color.FromUInt32(0xff000000 | color)))];
}

/// <summary>Paints only the visible line numbers; never inserts them into selectable code.</summary>
internal sealed class MarkdownCodeGutter : Control
{
    private static readonly StyledProperty<IBrush?> InkProperty = AvaloniaProperty.Register<MarkdownCodeGutter, IBrush?>("Ink");
    private readonly FindTextBlock _code;
    private readonly int[] _lineStarts;
    private Rect? _viewport;

    static MarkdownCodeGutter() => AffectsRender<MarkdownCodeGutter>(InkProperty);

    internal MarkdownCodeGutter(FindTextBlock code, string source)
    {
        _code = code;
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
            if (source[i] == '\n') starts.Add(i + 1);
        _lineStarts = starts.ToArray();
        IsHitTestVisible = false;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        Classes.Add("markdownCodeGutter");
        this[!InkProperty] = new DynamicResourceExtension("SecondaryTextBrush");
        EffectiveViewportChanged += (_, args) =>
        {
            _viewport = args.EffectiveViewport;
            InvalidateVisual();
        };
        _code.SizeChanged += (_, _) => InvalidateVisual();
        // A new wrap distribution can have the same total height.
        _code.LayoutUpdated += (_, _) =>
        {
            var current = _code.TextLayout;
            if (ReferenceEquals(_lastLayout, current)) return;
            _lastLayout = current;
            InvalidateVisual();
        };
    }

    private Avalonia.Media.TextFormatting.TextLayout? _lastLayout;
    internal int LineCount => _lineStarts.Length;
    internal double LineTop(int zeroBasedLine) => _code.TextLayout.HitTestTextPosition(_lineStarts[zeroBasedLine]).Y;

    protected override Size MeasureOverride(Size availableSize) => new(
        Format(new string('9', _lineStarts.Length.ToString(CultureInfo.InvariantCulture).Length), Brushes.Transparent).Width + 12, 0);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (GetValue(InkProperty) is not { } brush || Bounds.Height <= 0) return;
        var viewport = _viewport ?? new Rect(Bounds.Size);
        var top = Math.Max(0, viewport.Top);
        var bottom = Math.Min(Bounds.Height, viewport.Bottom);
        if (bottom < top || !double.IsFinite(top)) return;

        // Search the realized text layout instead of counting visual wraps. This
        // keeps line numbers aligned with source lines and skips offscreen work.
        var firstOffset = _code.TextLayout.HitTestPoint(new Point(0, top)).TextPosition;
        var index = Array.BinarySearch(_lineStarts, firstOffset);
        if (index < 0) index = Math.Max(0, ~index - 1);
        for (; index < _lineStarts.Length; index++)
        {
            var y = LineTop(index);
            if (y >= bottom) break;
            if (y + _code.LineHeight < top) continue;
            var label = Format((index + 1).ToString(CultureInfo.InvariantCulture), brush);
            context.DrawText(label, new Point(Bounds.Width - 8 - label.Width, y + Math.Max(0, (_code.LineHeight - label.Height) / 2)));
        }
    }

    private FormattedText Format(string value, IBrush color) => new(value, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, new Typeface(_code.FontFamily), _code.FontSize * 11 / 12, color);
}
