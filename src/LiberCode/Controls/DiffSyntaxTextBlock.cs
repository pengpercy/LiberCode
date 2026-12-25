using Avalonia;
using Avalonia.Controls;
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
