using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private const int MaximumSourceSyntaxCharacters = 64 * 1024;
    private SourceWrapOwner? _sourceSyntaxOwner;
    private Dictionary<int, (int Start, int Length, IReadOnlyList<MarkdownCodeSpan> Spans)>? _sourceSyntaxRows;

    private void WireInspectorSourceSyntax()
    {
        InspectorFileViewport.LayoutUpdated += (_, _) => RefreshInspectorSourceSyntax();
        DataContextChanged += (_, _) => RetireInspectorSourceSyntax();
        DetachedFromVisualTree += (_, _) => RetireInspectorSourceSyntax();
    }

    private void RefreshInspectorSourceSyntax()
    {
        // Reuse the current exact local, complete, nonediting source ownership
        // from the Files viewport. No file read or new provider authority.
        var current = CurrentSourceWrapOwner();
        var extension = current is null ? null : Path.GetExtension(current.File.FullPath);
        var language = string.Equals(extension, ".ts", StringComparison.OrdinalIgnoreCase) ? "typescript" :
            string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase) ? "csharp" :
            string.Equals(extension, ".java", StringComparison.OrdinalIgnoreCase) ? "java" : null;
        if (current is null || language is null || current.Source.Length is 0 or > MaximumSourceSyntaxCharacters)
        {
            RetireInspectorSourceSyntax();
            return;
        }
        if (_sourceSyntaxOwner is { } existing && SameSourceWrap(existing, current)) return;
        RetireInspectorSourceSyntax();
        _sourceSyntaxOwner = current;

        // Tokenize the single cached literal, not independently split lines:
        // block comments (and strings) can straddle CRLF or LF boundaries.
        var source = current.Source;
        var tokens = MarkdownCodeHighlight.Tokenize(language, source);
        var display = current.Workspace.InspectorFileLines;
        var literalSpans = SourceDisplaySpans(source, display);
        var rows = new Dictionary<int, (int, int, IReadOnlyList<MarkdownCodeSpan>)>();
        foreach (var line in display)
        {
            if (!literalSpans.TryGetValue(line.Number, out var span) || span.Length is 0 or > 2048 ||
                !source.AsSpan(span.Start, span.Length).SequenceEqual(line.Text.AsSpan())) continue;
            var end = span.Start + span.Length;
            var local = tokens.Where(token => token.Start < end && token.Start + token.Length > span.Start)
                .Select(token =>
                {
                    var start = Math.Max(span.Start, token.Start);
                    return new MarkdownCodeSpan(start - span.Start,
                        Math.Min(end, token.Start + token.Length) - start, token.Tone);
                }).ToArray();
            if (local.Length > 0) rows[line.Number] = (span.Start, span.Length, local);
        }
        _sourceSyntaxRows = rows;
        foreach (var row in FileLines.GetVisualDescendants().OfType<FindTextBlock>())
            ApplyInspectorSourceSyntax(row);
    }

    private void ApplyInspectorSourceSyntax(FindTextBlock row)
    {
        if (_sourceSyntaxOwner is { } owner && CurrentSourceWrapOwner() is { } current && SameSourceWrap(owner, current) &&
            _sourceSyntaxRows is { } map && row is { IsSourceLine: true, DataContext: InspectorFileLine { Number: > 0 } line } &&
            row.IsAttachedToVisualTree() && FileLines.IsVisualAncestorOf(row) && map.TryGetValue(line.Number, out var span) &&
            row.Text == line.Text && owner.Source.AsSpan(span.Start, span.Length).SequenceEqual(line.Text.AsSpan()))
            row.SetSourceSyntax(line, line.Text, span.Spans);
        else
            row.SetSourceSyntax(null, null, null);
    }

    private void RetireInspectorSourceSyntax()
    {
        if (_sourceSyntaxOwner is null && _sourceSyntaxRows is null) return;
        _sourceSyntaxOwner = null;
        _sourceSyntaxRows = null;
        foreach (var row in FileLines.GetVisualDescendants().OfType<FindTextBlock>())
            row.SetSourceSyntax(null, null, null);
    }
}
