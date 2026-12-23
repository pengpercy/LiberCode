using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTableBreakBoundaries()
    {
        const string outsideText = "Outside <br> and <a title='<br>'>X</a> stay literal.";
        const string literal = "a<br class='x'>b<BR / >c</br>d\\<br>e<a title='<br>'>X</a><img alt=\"<BR />\">";
        const string source = outsideText + "\n\n" +
            "| Label | Note |\n| --- | --- |\n| " + literal + "<br>next | `<BR />` |";
        // Exercise both the ordinary chat policy and the default read-only
        // file preview policy. A break inside an inert tag attribute must not
        // be reinterpreted just because external chat links are disabled.
        foreach (var externalLinks in new[] { true, false })
        {
            var markdown = new MarkdownBody { SourceText = source, OpenChatLinksExternally = externalLinks };
            var window = new Window { Width = 1000, Height = 460, Content = markdown };
            window.Show();
            try
            {
                Pump(180);
                var blocks = markdown.GetVisualDescendants().OfType<FindTextBlock>().Where(cell => cell.IsEffectivelyVisible).ToArray();
                var outside = blocks.Single(block => Visible(block) == outsideText);
                var tableCells = blocks.Where(cell => cell.GetVisualParent() is Border border &&
                    border.GetVisualParent() is Grid table && table.RowDefinitions.Count == 2 &&
                    table.ColumnDefinitions.Count == 2).ToArray();
                Require(tableCells.Length == 4, "actual boundary fixture retains its two-by-two native table");
                var body = tableCells.Single(cell => cell.GetVisualParent() is Border border && Grid.GetRow(border) == 1 && Grid.GetColumn(border) == 0);
                var code = tableCells.Single(cell => cell.GetVisualParent() is Border border && Grid.GetRow(border) == 1 && Grid.GetColumn(border) == 1);
                Require(Visible(body) == literal + "\nnext" && Visible(code) == "<BR />" &&
                    !outside.Inlines!.OfType<LineBreak>().Any() && body.Inlines!.OfType<LineBreak>().Count() == 1 &&
                    !body.Inlines!.OfType<InlineUIContainer>().Any() &&
                    !code.Inlines!.OfType<LineBreak>().Any() && code.Inlines!.OfType<InlineUIContainer>().Count() == 1 &&
                    markdown.SourceText == source, "exactly one top-level table break; prose, malformed/attribute-bearing/escaped tags and literal code unchanged in both link policies");
            }
            finally { window.Close(); }
        }
        Console.WriteLine("native markdown table break boundaries accepted: both link policies preserve attribute contents, non-table prose, malformed and attributed tags, escaped markup and inline code");
        static string Visible(FindTextBlock cell) => (string)typeof(FindTextBlock).GetMethod("VisibleMarkdownCellText",
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(cell, null)!;
    }
}
