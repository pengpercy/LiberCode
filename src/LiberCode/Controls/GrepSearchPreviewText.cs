using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Contracts;

namespace LiberCode.Controls;

/// <summary>Render untrusted provider excerpts as selectable runs, never links.</summary>
public sealed class GrepSearchPreviewText : SelectableTextBlock
{
    public static readonly StyledProperty<ToolSearchDisplayLine?> LineProperty =
        AvaloniaProperty.Register<GrepSearchPreviewText, ToolSearchDisplayLine?>(nameof(Line));

    public ToolSearchDisplayLine? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != LineProperty) return;
        var runs = Inlines!;
        runs.Clear();
        if (Line is not { Preview: { Length: > 0 and <= 512 } preview, Marks: { Count: <= 128 } spans }) return;
        var cursor = 0;
        foreach (var span in spans)
        {
            if (span is null || span.Offset < cursor || span.Offset >= preview.Length ||
                span.Length <= 0 || span.Length > preview.Length - span.Offset)
            {
                runs.Clear();
                runs.Add(new Run(preview));
                return;
            }
            if (cursor < span.Offset) runs.Add(new Run(preview[cursor..span.Offset]));
            var mark = new Run(preview.Substring(span.Offset, span.Length)) { FontWeight = FontWeight.SemiBold };
            mark[!Run.BackgroundProperty] = new DynamicResourceExtension("WarningSurfaceBrush");
            runs.Add(mark);
            cursor = span.Offset + span.Length;
        }
        if (cursor < preview.Length) runs.Add(new Run(preview[cursor..]));
    }
}
