using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void StreamedInsights()
    {
        const string source = "Settled\n\n> quote\n★ Insight ───\n\n  ★ Insight ───\nFirst\n\n" +
            "````txt\n  ───\n```\n````\n[link](https://example.invalid/)\n<script>untouched</script>\n  ───\n\nAfter";
        var streamed = new MarkdownBody();
        var full = new MarkdownBody();
        var window = new Window { Width = 720, Height = 500, Content = streamed };
        window.Show();
        try
        {
            for (var end = 0; end <= source.Length; end++)
            {
                var prefix = source[..end];
                streamed.SourceText = prefix;
                full.SourceText = prefix;
                Require(CalloutText(streamed).SequenceEqual(CalloutText(full)),
                    $"stream append and cold render agree at UTF-16 offset {end}");
                var projected = ThreadFind.VisibleMarkdownBlocks(prefix).Where(block => block.StartsWith("Insight", StringComparison.Ordinal));
                Require(CalloutText(streamed).SequenceEqual(projected), $"streamed callout and find text agree at offset {end}");
            }
            Pump(80);
            var card = streamed.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("transcriptInsight"));
            var textBlock = card.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(!card.GetVisualDescendants().OfType<Button>().Any() && textBlock.Text is { } text &&
                (textBlock.Inlines?.Count ?? 0) == 0 && text.Contains("[link](https://example.invalid/)", StringComparison.Ordinal) &&
                text.Contains("<script>untouched</script>", StringComparison.Ordinal) &&
                !text.Contains("After", StringComparison.Ordinal), "callout body is text-only and closes before following prose");
        }
        finally { window.Close(); }
        Console.WriteLine("Streamed insight: every prefix equals cold render and find text; links and raw HTML are inert.");
    }

    private static IEnumerable<string> CalloutText(MarkdownBody control) =>
        control.Content is StackPanel panel
            ? panel.Children.OfType<Border>().Where(border => border.Classes.Contains("transcriptInsight"))
                .SelectMany(border => InsightTextBlocks(border).Select(text => text.Text!))
            : [];

    internal static void NestedInsights()
    {
        const string source = "> quote and lazy opener\n★ Insight ───\n\n  ★ Insight ───\nIntro\n" +
            "> quoted link [x](https://example.invalid/)\n>> nested <script>literal</script>\n" +
            "> ````txt\n> > not a deeper quote\n>   ───\n> ````\n> still in quote\n" +
            "Unquoted\n  ───\n\nAfter";
        var streamed = new MarkdownBody();
        var cold = new MarkdownBody();
        var window = new Window { Width = 740, Height = 530, Content = streamed };
        window.Show();
        try
        {
            for (var end = 0; end <= source.Length; end++)
            {
                streamed.SourceText = cold.SourceText = source[..end];
                Require(CalloutText(streamed).SequenceEqual(CalloutText(cold)), $"nested quote prefix {end} matches cold rendering");
            }
            Pump(90);
            var card = streamed.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("transcriptInsight"));
            var blocks = InsightTextBlocks(card).ToArray();
            Require(blocks.Select(block => block.Text).SequenceEqual(
                ThreadFind.VisibleMarkdownBlocks(source).Skip(1).SkipLast(1)), "nested native selectable rows match find projection");
            Require(blocks.Length == 5 && card.GetVisualDescendants().OfType<Border>()
                .Count(x => x.Classes.Contains("transcriptInsightQuote")) == 4,
                "explicit conversation quote depths render as native nested rails, including a quoted fenced block");
            Require(blocks[1].Text!.Contains("[x](https://example.invalid/)", StringComparison.Ordinal) &&
                blocks[2].Text!.Contains("<script>literal</script>", StringComparison.Ordinal) &&
                blocks[3].Text!.Contains("> not a deeper quote", StringComparison.Ordinal) &&
                !card.GetVisualDescendants().OfType<Button>().Any(), "nested Markdown links/HTML/fence content stay inert");
        }
        finally { window.Close(); }
        Console.WriteLine("Nested insight: explicit quote rail depths, fence boundaries, inert link/HTML and prefix parity.");
    }

    private static IEnumerable<FindTextBlock> InsightTextBlocks(Control? node) => node switch
    {
        FindTextBlock text => [text],
        Border border => InsightTextBlocks(border.Child),
        StackPanel panel => panel.Children.SelectMany(InsightTextBlocks),
        _ => []
    };
}
