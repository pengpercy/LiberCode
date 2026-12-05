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
            Require(!card.GetVisualDescendants().OfType<Button>().Any() && card.Child is FindTextBlock { Text: { } text } textBlock &&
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
                .Select(border => ((FindTextBlock)border.Child!).Text!)
            : [];
}
