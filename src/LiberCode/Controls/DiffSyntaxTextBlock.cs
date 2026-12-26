using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

/// <summary>Changes body text keeps the exact native selection surface; optional foreground only.</summary>
public sealed class DiffSyntaxTextBlock : SelectableTextBlock
{
    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);
    private object? _syntaxRow;
    private string? _literal;
    private IReadOnlyList<MarkdownCodeSpan>? _spans;
    private Func<bool>? _owns;
    private bool _themeSubscribed;
    private object? _wordRow;
    private string? _wordLiteral;
    private (int Start, int Length)? _wordSpan;
    private Func<bool>? _ownsWord;
    private bool _wordAddition;
    private bool _wordThemeSubscribed;

    internal void SetDiffWordMark(object? row, string? literal, (int Start, int Length)? span,
        bool addition, Func<bool>? owns)
    {
        if (!ReferenceEquals(DataContext, row) || Text != literal || literal is null ||
            span is not { } range || range.Start < 0 || range.Length <= 0 ||
            range.Start > literal.Length - range.Length || owns is null)
        {
            row = null; literal = null; span = null; owns = null;
        }
        _ownsWord = owns;
        if (ReferenceEquals(row, _wordRow) && literal == _wordLiteral &&
            span == _wordSpan && addition == _wordAddition) return;
        _wordRow = row; _wordLiteral = literal; _wordSpan = span; _wordAddition = addition;
        if (!_wordThemeSubscribed && span is not null)
        {
            _wordThemeSubscribed = true;
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }
        InvalidateVisual();
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        // Only background ink: native layout, selection and copy remain the
        // original SelectableTextBlock surface. No literal or run changes.
        if (_wordSpan is { } span && _wordRow is not null && ReferenceEquals(DataContext, _wordRow) &&
            Text == _wordLiteral && SelectionStart == SelectionEnd && _ownsWord?.Invoke() == true &&
            this.TryFindResource(_wordAddition ? "DiffAddWordBrush" : "DiffRemoveWordBrush",
                ActualThemeVariant, out var resource) && resource is IBrush brush)
        {
            foreach (var rect in TextLayout.HitTestTextRange(span.Start, span.Length))
                context.FillRectangle(brush, rect.Translate(new Vector(origin.X, origin.Y)));
        }
        base.RenderTextLayout(context, origin);
    }


    internal void SetDiffSyntax(object? row, string? literal, IReadOnlyList<MarkdownCodeSpan>? spans, Func<bool>? owns)
    {
        if (!ReferenceEquals(DataContext, row) || Text != literal || spans is not { Count: > 0 } || owns is null)
        {
            row = null;
            literal = null;
            spans = null;
            owns = null;
        }
        _owns = owns;
        if (ReferenceEquals(row, _syntaxRow) && literal == _literal && ReferenceEquals(spans, _spans)) return;
        _syntaxRow = row;
        _literal = literal;
        _spans = spans;
        // Colored runs can have glyph-sized hit regions at a token boundary.
        // Only an owned colored code row gets a transparent native hit area;
        // unsupported/plain peers keep their original hit behavior.
        Classes.Set("diffSyntaxHitSurface", spans is not null);
        if (!_themeSubscribed && spans is not null)
        {
            _themeSubscribed = true;
            ActualThemeVariantChanged += (_, _) =>
            {
                if (_spans is not null) InvalidateTextLayout();
            };
        }
        InvalidateTextLayout();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if ((change.Property == DataContextProperty || change.Property == TextProperty) && _syntaxRow is not null &&
            (!ReferenceEquals(DataContext, _syntaxRow) || Text != _literal))
            SetDiffSyntax(null, null, null, null);
        if ((change.Property == DataContextProperty || change.Property == TextProperty) && _wordRow is not null &&
            (!ReferenceEquals(DataContext, _wordRow) || Text != _wordLiteral))
            SetDiffWordMark(null, null, null, false, null);
    }

    protected override TextLayout CreateTextLayout(string? text)
    {
        var ordinary = base.CreateTextLayout(text);
        if (_spans is not { Count: > 0 } spans || _syntaxRow is null ||
            !ReferenceEquals(DataContext, _syntaxRow) || text is null || text != _literal ||
            text.Length is 0 or > 2048 || SelectionStart != SelectionEnd || _owns?.Invoke() != true)
            return ordinary;
        return LiteralSyntaxLayout.WithForeground(this, ordinary, text, spans);
    }
}
