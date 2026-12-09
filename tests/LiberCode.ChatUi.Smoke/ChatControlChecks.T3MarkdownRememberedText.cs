using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeMarkdownRememberedText()
    {
        const string source = "# Title\n\nText with `code` and **bold**.";
        var markdown = new MarkdownBody { SourceText = source };
        var window = new Window { Width = 720, Height = 350, Content = markdown };
        window.Show();
        try
        {
            Pump(80);
            var mounted = (StackPanel)markdown.Content!;
            var blocks = mounted.Children.OfType<FindTextBlock>().ToArray();
            Require(mounted.Children.Count == 2 && blocks.Length == 2 &&
                blocks[0].FontWeight == FontWeight.SemiBold &&
                blocks[0].Inlines!.OfType<Run>().Single().Text == "Title" &&
                blocks[1].Inlines!.OfType<InlineUIContainer>().Count() == 1 &&
                blocks[1].Inlines!.OfType<Run>().Any(run => run.Text == "bold" && run.FontWeight == FontWeight.SemiBold),
                "the actual native Markdown tree realizes the heading, code and emphasis from the frozen sample");
            Require(ThreadFind.VisibleMarkdownBlocks(source).SequenceEqual(["Title", "Text with code and bold."]),
                "native find projects the visible text exactly");

            var repeatedSource = new string(source.ToCharArray());
            Require(!ReferenceEquals(source, repeatedSource) && repeatedSource == source,
                "the repeat is an equal value from an independent source object");
            markdown.SourceText = repeatedSource;
            AssertSameTree();
            markdown.FindQuery = "bold";
            AssertSameTree();
            Require(blocks.All(block => block.FindQuery == "bold") && markdown.SourceText == source,
                "search updates the realized text blocks without altering Markdown source");
            markdown.FindQuery = null;
            AssertSameTree();
            Require(blocks.All(block => block.FindQuery is null) && markdown.SourceText == source,
                "clearing search also keeps the exact source and mounted controls");

            // Avalonia controls are parented, not immutable elements that can
            // be shared across mounts as in the T3 React renderer.
            var distinct = new MarkdownBody { SourceText = source };
            Require(!ReferenceEquals(distinct.Content, mounted), "independent native mounts cannot share mutable controls");

            markdown.SourceText = "# Updated\n\nNew literal.";
            var changed = (StackPanel)markdown.Content!;
            Require(!ReferenceEquals(changed, mounted) &&
                changed.Children.OfType<FindTextBlock>().First().Inlines!.OfType<Run>().Single().Text == "Updated",
                "different Markdown replaces the rendered content instead of leaving stale text");

            void AssertSameTree()
            {
                Pump(60);
                Require(ReferenceEquals(mounted, markdown.Content) && mounted.Children.Count == 2 &&
                    ReferenceEquals(mounted.Children[0], blocks[0]) && ReferenceEquals(mounted.Children[1], blocks[1]),
                    "identical text or search state keeps the same native control tree");
            }
        }
        finally { window.Close(); }
    }
}
