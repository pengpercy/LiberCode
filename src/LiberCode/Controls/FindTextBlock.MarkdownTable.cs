using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;

namespace LiberCode.Controls;

public sealed partial class FindTextBlock
{
    internal Func<Task>? CopyTableCsv { get; set; }
    internal Func<Task>? CopyTableForChat { get; set; }
    private MenuItem? _copyTablePngMenuItem;
    internal Func<Task>? CopyTablePng { get; set; }
    internal Func<bool>? CanCopyTablePng { get; set; }
    internal Func<Task>? CopyTableHtml { get; set; }

    // Read the current rendered inlines without modifying the selection or
    // copying replacement characters, non-text icons, or a link destination.
    internal string VisibleMarkdownCellText()
    {
        if (Text is { } literal) return literal;
        if (Inlines is not { } inlines) return "";
        var output = new StringBuilder();
        var offset = 0;
        var labelIndex = 0;
        foreach (var inline in inlines) Append(inline);
        return output.ToString();

        void Append(Inline inline)
        {
            switch (inline)
            {
                case Run run:
                    output.Append(run.Text);
                    offset += run.Text?.Length ?? 0;
                    break;
                case Span span:
                    foreach (var child in span.Inlines) Append(child);
                    break;
                case LineBreak:
                    output.Append('\n');
                    offset++;
                    break;
                case InlineUIContainer ui:
                    if (_inlineLabels is { } labels)
                    {
                        while (labelIndex < labels.Count && labels[labelIndex].Offset < offset) labelIndex++;
                        if (labelIndex < labels.Count && labels[labelIndex].Offset == offset &&
                            ui.Child is { IsVisible: true })
                            output.Append(labels[labelIndex].Label);
                    }
                    offset++;
                    break;
                default:
                    offset++;
                    break;
            }
        }
    }
}
