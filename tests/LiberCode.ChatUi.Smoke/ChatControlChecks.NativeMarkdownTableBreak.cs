using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTableBreak()
    {
        // Frozen mobile markdownHtml.test.ts:79 body and literal code cell.
        // Native GFM requires three separator dashes; this is the only fixture
        // syntax adaptation. HTML anchors remain literal and never navigable.
        const string source = "| Status | Preview URL |\n| --- | --- |\n" +
            "| Done | <a href='https://commit.example.com'>Commit</a><br><a href='https://branch.example.com'>Branch</a> |\n" +
            "| • One<br/>• Two<BR />**Three** | `<br>` |";
        const string anchors = "<a href='https://commit.example.com'>Commit</a>";
        const string branch = "<a href='https://branch.example.com'>Branch</a>";
        var markdown = new MarkdownBody { SourceText = source, OpenChatLinksExternally = true };
        var window = new Window { Width = 1000, Height = 460, Content = markdown };
        window.Show();
        try
        {
            Pump(180);
            var cells = markdown.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(cell => cell.IsEffectivelyVisible && cell.GetVisualParent() is Border border &&
                    border.GetVisualParent() is Grid table && table.RowDefinitions.Count == 3 &&
                    table.ColumnDefinitions.Count == 2).ToArray();
            Require(cells.Length == 6, "actual mounted native table has exactly three rows and two cells per row");
            var table = cells[0].GetVisualParent()!.GetVisualParent();
            Require(cells.All(cell => ReferenceEquals(cell.GetVisualParent()!.GetVisualParent(), table)) &&
                cells.Select(cell => ((Border)cell.GetVisualParent()!)).Select(border =>
                    (Grid.GetRow(border), Grid.GetColumn(border))).Distinct().Count() == 6,
                "all six physically laid-out cells share the same original table grid");
            var header0 = Cell(0, 0);
            var header1 = Cell(0, 1);
            var done = Cell(1, 0);
            var anchorCell = Cell(1, 1);
            var breaks = Cell(2, 0);
            var code = Cell(2, 1);
            Require(Visible(header0) == "Status" && Visible(header1) == "Preview URL" && Visible(done) == "Done" &&
                breaks.Bounds.Width > 0 && breaks.Bounds.Height > 0 && code.Bounds.Width > 0 &&
                code.Bounds.Height > 0 && Visible(code) == "<br>" && code.Inlines!.OfType<InlineUIContainer>().Count() == 1 &&
                breaks.Inlines!.OfType<Run>().Any(run => run.Text == "Three" && run.FontWeight == FontWeight.SemiBold),
                "native table, strong text and the literal inline-code pill are mounted");
            Require(!anchorCell.Inlines!.OfType<InlineUIContainer>().Any() &&
                markdown.SourceText == source, "literal HTML anchors confer no navigation, and raw source remains exact");
            var actual = Visible(breaks);
            var actualAnchors = Visible(anchorCell);
            var oldBreaks = actual == "• One<br/>• Two<BR />Three" && actualAnchors == anchors + "<br>" + branch &&
                !breaks.Inlines!.OfType<LineBreak>().Any() && !anchorCell.Inlines!.OfType<LineBreak>().Any();
            Console.WriteLine("native markdown table break preflight: mounted three-by-two table, strong text, literal inline code and inert HTML anchors, raw source unchanged");
            if (oldBreaks)
                Console.WriteLine("native markdown table break old outcome: actual native table cells render literal HTML break tags instead of line breaks");
            Require(actual == "• One\n• Two\nThree" && actualAnchors == anchors + "\n" + branch &&
                breaks.Inlines!.OfType<LineBreak>().Count() == 2 && anchorCell.Inlines!.OfType<LineBreak>().Count() == 1,
                "native markdown table break red: literal table break tags must render as native line breaks without splitting rows or changing code");
            Require(Visible(code) == "<br>" && code.Inlines!.OfType<InlineUIContainer>().Count() == 1 &&
                breaks.Inlines!.OfType<Run>().Any(run => run.Text == "Three" && run.FontWeight == FontWeight.SemiBold) &&
                markdown.SourceText == source && !anchorCell.Inlines!.OfType<InlineUIContainer>().Any(),
                "new line breaks preserve raw copy source, strong text, literal code and inert anchors");
            // The serializers consume actual rendered labels, not a rebuilt
            // test-only table or a system clipboard. Existing copy spacing stays.
            var rows = Enumerable.Range(0, 3).Select(row => new[] { Visible(Cell(row, 0)), Visible(Cell(row, 1)) }).ToArray();
            var (html, plain) = MarkdownTableHtml.Serialize(rows, ["---", "---"]);
            Require(plain == "Status\tPreview URL\nDone\t" + anchors + " " + branch + "\n• One • Two Three\t<br>" &&
                html.Contains("<td align=\"left\">• One • Two Three</td><td align=\"left\">&lt;br&gt;</td>", StringComparison.Ordinal) &&
                html.Contains("&lt;a href=", StringComparison.Ordinal) && !html.Contains("<a href=", StringComparison.Ordinal),
                "existing copy serializers preserve rendered cell text without creating active links or altering raw source");
            Console.WriteLine("native markdown table break accepted: native breaks inside same row, literal code and inert anchors preserved, visible copy labels unchanged by source");
            FindTextBlock Cell(int row, int column) => cells.Single(cell =>
                cell.GetVisualParent() is Border border && Grid.GetRow(border) == row && Grid.GetColumn(border) == column);
            static string Visible(FindTextBlock cell) => (string)typeof(FindTextBlock).GetMethod("VisibleMarkdownCellText",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(cell, null)!;
        }
        finally { window.Close(); }
    }
}
