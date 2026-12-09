using Avalonia.Controls;
using Avalonia.Controls.Documents;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeMarkdownStreamBlocks()
    {
        // Establish a settled prefix so each prefix also checks the fast path,
        // not just repeatedly making fresh controls for the entire message.
        const string settled = "## Step 1: Install\n\nFirst paragraph.\n\nSecond paragraph.\n\n";
        string[] tails =
        [
            "Next paragraph with `code` and **bold**.\n\nFinal text.",
            "- one\n- two\n\n- loose three\n  continued\n\nAfter the list.",
            "| a | b |\n| - | - |\n| 1 | 2 |\n\nAfter the table.",
            "```text\na\n\nb\n```\n\nTail\n\n~~~\nx\n\n~~~~\n\nend"
        ];
        foreach (var tail in tails)
        {
            var live = new MarkdownBody { SourceText = settled };
            var first = ((StackPanel)live.Content!).Children[0];
            Require(first is FindTextBlock heading && heading.Inlines!.OfType<Run>().Single().Text == "Step 1: Install",
                "punctuated heading is a distinct native block");
            var source = settled + tail;
            for (var end = settled.Length + 1; end <= source.Length; end++)
            {
                var prefix = source[..end];
                live.SourceText = prefix;
                var fresh = new MarkdownBody { SourceText = prefix };
                Require(live.SourceText == prefix &&
                    StreamBlockSnapshot((Control)live.Content!).SequenceEqual(StreamBlockSnapshot((Control)fresh.Content!)),
                    $"native incremental block structure and display must match a fresh render for each prefix ({end})");
                Require(ReferenceEquals(first, ((StackPanel)live.Content!).Children[0]),
                    "a settled heading must remain mounted when following blocks stream");
            }
        }
    }

    private static IEnumerable<string?> StreamBlockSnapshot(Control root)
    {
        yield return root.GetType().Name;
        yield return string.Join(" ", root.Classes);
        if (root is TextBlock text)
        {
            yield return text.Text;
            foreach (var run in text.Inlines?.OfType<Run>() ?? Enumerable.Empty<Run>())
            {
                yield return run.Text;
                yield return run.FontWeight.ToString();
            }
        }
        var children = root switch
        {
            Panel panel => panel.Children.OfType<Control>(),
            Border { Child: { } child } => new[] { child }.AsEnumerable(),
            ContentControl { Content: Control child } => new[] { child }.AsEnumerable(),
            _ => Enumerable.Empty<Control>()
        };
        foreach (var child in children)
            foreach (var item in StreamBlockSnapshot(child))
                yield return item;
        yield return null;
    }
}
