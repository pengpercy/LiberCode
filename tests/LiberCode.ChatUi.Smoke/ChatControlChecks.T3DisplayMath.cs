using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeDisplayMath()
    {
        const string fraction = @"\frac{a}{b}";
        const string aligned = @"\begin{aligned} a &= b \\ c &= d \end{aligned}";
        const string source = "$$\n" + fraction + "\n$$\nWhere\n\\[\n" + aligned + "\n\\]\nholds.";
        var body = new MarkdownBody();
        var window = new Window { Width = 810, Height = 480, Content = body };
        window.Show();
        try
        {
            // Every prefix, including delimiters typed one character at a time.
            for (var end = 1; end <= source.Length; end++)
            {
                body.SourceText = source[..end];
                var cold = new MarkdownBody { SourceText = body.SourceText };
                Require(Displays(body).SequenceEqual(Displays(cold)),
                    $"incremental and fresh display agree at offset {end}");
            }
            Pump(80);
            Require(Displays(body).SequenceEqual([fraction, aligned]) &&
                ThreadFind.VisibleMarkdownBlocks(body.SourceText).SequenceEqual([fraction, "Where", aligned, "holds."]) &&
                body.SourceText == source,
                "native display blocks retain exact TeX and leave surrounding prose and stored source intact");
            body.SourceText = "Prefix\n\\[\nx\n- y\n# z";
            Require(!Displays(body).Any(), "an unfinished display remains unclassified");
            body.SourceText += "\n\\]\nafter";
            Pump(70);
            Require(Displays(body).SequenceEqual(["x\n- y\n# z"]) &&
                ThreadFind.VisibleMarkdownBlocks(body.SourceText).SequenceEqual(["Prefix", "x\n- y\n# z", "after"]),
                "closing a streamed display treats Markdown-looking lines as inert TeX");
            body.SourceText = "```text\n$$\n$x$\n$$\n```\nIt costs $5 and $10.";
            Require(!Displays(body).Any(), "fenced code and prices do not create display formula rows");
        }
        finally { window.Close(); }

        static IEnumerable<string?> Displays(MarkdownBody markdown) =>
            ((StackPanel)markdown.Content!).Children.OfType<FindTextBlock>()
                .Where(block => block.Classes.Contains("markdownDisplayMath")).Select(block => block.Text);
    }
}
