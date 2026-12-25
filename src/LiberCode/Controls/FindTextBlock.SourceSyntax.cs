using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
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

        return LiteralSyntaxLayout.WithForeground(this, ordinary, text, syntax);
    }
}
