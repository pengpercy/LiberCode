using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

/// <summary>Displays parsed document text only as native runs, not as HTML/Markdown or hyperlinks.</summary>
public sealed class InspectorStyledTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<StyledTextDocument?> DocumentProperty =
        AvaloniaProperty.Register<InspectorStyledTextBlock, StyledTextDocument?>(nameof(Document));

    public StyledTextDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FontSizeProperty)
        {
            // Font-size-only presentation must keep the existing inlines
            // and selection. Explicit script sizes otherwise retain the old
            // inherited baseline after a reading-size change.
            if (Inlines is not null)
                foreach (var run in Inlines.OfType<Run>())
                    if (run.BaselineAlignment is BaselineAlignment.Superscript or BaselineAlignment.Subscript)
                        run.FontSize = FontSize * 0.75;
            return;
        }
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
                if (marks.HasFlag(DocumentTextMarks.Bold)) inline.FontWeight = FontWeight.Bold;
                if (marks.HasFlag(DocumentTextMarks.Italic)) inline.FontStyle = FontStyle.Italic;
                if ((marks & (DocumentTextMarks.Underline | DocumentTextMarks.Strike)) != 0)
                {
                    var decorations = new TextDecorationCollection();
                    if (marks.HasFlag(DocumentTextMarks.Underline))
                        decorations.Add(new() { Location = TextDecorationLocation.Underline });
                    if (marks.HasFlag(DocumentTextMarks.Strike))
                        decorations.Add(new() { Location = TextDecorationLocation.Strikethrough });
                    inline.TextDecorations = decorations;
                }
                if (marks.HasFlag(DocumentTextMarks.Superscript) || marks.HasFlag(DocumentTextMarks.Subscript))
                {
                    inline.BaselineAlignment = marks.HasFlag(DocumentTextMarks.Superscript)
                        ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
                    inline.FontSize = FontSize * 0.75;
                }
                inlines.Add(inline);
            }
        }
        Inlines = inlines;
    }
}
