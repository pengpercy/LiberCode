using Avalonia;
using Avalonia.Controls.Documents;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public sealed partial class FindTextBlock
{
    public static readonly StyledProperty<string?> WorkLogOutputProperty =
        AvaloniaProperty.Register<FindTextBlock, string?>(nameof(WorkLogOutput));

    public string? WorkLogOutput
    {
        get => GetValue(WorkLogOutputProperty);
        set => SetValue(WorkLogOutputProperty, value);
    }

    private readonly List<(Run Run, MarkdownCodeTone Tone)> _workLogColoredRuns = [];
    private bool _workLogThemeSubscribed;
    private bool _workLogOutputActive;

    private void RenderWorkLogOutput()
    {
        _workLogOutputActive = true;
        var source = WorkLogOutput;
        var start = SelectionStart;
        var end = SelectionEnd;
        _workLogColoredRuns.Clear();
        var spans = source is not null && WorkLogJsonClassifier.IsJsonToolText(source)
            ? MarkdownCodeHighlight.Tokenize("json", source) : [];
        // Clear old representation before replacing it. Neither source nor inline
        // objects are shared between work log rows.
        Inlines?.Clear();
        Text = null;
        if (spans.Count == 0 || source is null)
            Text = source;
        else
        {
            var collection = new InlineCollection();
            var previous = 0;
            foreach (var span in spans)
            {
                if (span.Start > previous) collection.Add(new Run(source[previous..span.Start]));
                var run = new Run(source.Substring(span.Start, span.Length));
                collection.Add(run);
                _workLogColoredRuns.Add((run, span.Tone));
                previous = span.Start + span.Length;
            }
            if (previous < source.Length) collection.Add(new Run(source[previous..]));
            Inlines = collection;
            if (!_workLogThemeSubscribed)
            {
                ActualThemeVariantChanged += (_, _) => RefreshWorkLogColors();
                _workLogThemeSubscribed = true;
            }
            RefreshWorkLogColors();
        }

        var length = source?.Length ?? 0;
        SelectionStart = Math.Clamp(start, 0, length);
        SelectionEnd = Math.Clamp(end, 0, length);
        _findSpans = null;
        InvalidateVisual();
    }

    private void RefreshWorkLogColors()
    {
        foreach (var (run, tone) in _workLogColoredRuns)
            run.Foreground = MarkdownCodePresentation.SyntaxBrush(ActualThemeVariant, tone);
    }
}
