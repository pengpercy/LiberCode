using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

/// <summary>Displays parsed RTF only as native runs, not as HTML/Markdown or hyperlinks.</summary>
public sealed class InspectorRtfTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<RtfTextDocument?> DocumentProperty =
        AvaloniaProperty.Register<InspectorRtfTextBlock, RtfTextDocument?>(nameof(Document));

    public RtfTextDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DocumentProperty) return;

        var inlines = new InlineCollection();
        if (Document is { } doc)
        {
            foreach (var segment in doc.Runs)
            {
                if (segment.Text == "\n")
                {
                    inlines.Add(new LineBreak());
                    continue;
                }

                var marks = segment.Marks;
                var inline = new Run(segment.Text);
                if (marks.HasFlag(RtfTextMarks.Bold)) inline.FontWeight = FontWeight.Bold;
                if (marks.HasFlag(RtfTextMarks.Italic)) inline.FontStyle = FontStyle.Italic;
                if ((marks & (RtfTextMarks.Underline | RtfTextMarks.Strike)) != 0)
                {
                    var decorations = new TextDecorationCollection();
                    if (marks.HasFlag(RtfTextMarks.Underline))
                        decorations.Add(new() { Location = TextDecorationLocation.Underline });
                    if (marks.HasFlag(RtfTextMarks.Strike))
                        decorations.Add(new() { Location = TextDecorationLocation.Strikethrough });
                    inline.TextDecorations = decorations;
                }
                if (marks.HasFlag(RtfTextMarks.Superscript) || marks.HasFlag(RtfTextMarks.Subscript))
                {
                    inline.BaselineAlignment = marks.HasFlag(RtfTextMarks.Superscript)
                        ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
                    inline.FontSize = FontSize * 0.75;
                }
                inlines.Add(inline);
            }
        }
        Inlines = inlines;
    }
}
