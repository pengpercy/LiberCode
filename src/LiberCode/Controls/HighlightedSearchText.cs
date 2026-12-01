using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public sealed class HighlightedSearchText : TextBlock
{
    public static readonly StyledProperty<string> ValueProperty =
        AvaloniaProperty.Register<HighlightedSearchText, string>(nameof(Value), "");

    public static readonly StyledProperty<ThreadSearchQuery?> QueryProperty =
        AvaloniaProperty.Register<HighlightedSearchText, ThreadSearchQuery?>(nameof(Query));

    public string Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public ThreadSearchQuery? Query
    {
        get => GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ValueProperty && change.Property != QueryProperty) return;

        var value = Value ?? "";
        var spans = Query?.HighlightSpans(value) ?? [];
        var inlines = Inlines!;
        inlines.Clear();
        var cursor = 0;
        foreach (var span in spans)
        {
            if (cursor < span.Start) inlines.Add(new Run(value[cursor..span.Start]));
            var highlight = new Run(value.Substring(span.Start, span.Length)) { FontWeight = FontWeight.SemiBold };
            highlight[!Run.ForegroundProperty] = new DynamicResourceExtension("PrimaryTextBrush");
            inlines.Add(highlight);
            cursor = span.Start + span.Length;
        }
        if (cursor < value.Length) inlines.Add(new Run(value[cursor..]));
    }
}
