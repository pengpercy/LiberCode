using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeFenceClosure()
    {
        var body = new MarkdownBody();
        var window = new Window { Width = 640, Height = 540, Content = body };
        window.Show();
        try
        {
            const string quote = "> ```text\r\n> line\r\n>   <fixture>\r";
            Verify(quote, (false, "line\n  <fixture>"));
            Verify(quote + "\n> ```", (true, "line\n  <fixture>"));
            Verify(quote + "\n```text\r\noutside\r\n```",
                (false, "line\n  <fixture>"), (true, "outside"));
        }
        finally { window.Close(); }

        void Verify(string source, params (bool Closed, string Text)[] expected)
        {
            body.SourceText = source;
            Pump(150);
            var cards = body.GetVisualDescendants().OfType<Border>()
                .Where(card => card.Classes.Contains("markdownCodeBlock")).ToArray();
            Require(cards.Length == expected.Length, "a quoted fence does not absorb the next outer fence");
            Require(cards[0].GetVisualAncestors().OfType<Border>()
                .Any(parent => parent.Classes.Contains("markdownCodeQuote")) &&
                (cards.Length < 2 || !cards[1].GetVisualAncestors().OfType<Border>()
                    .Any(parent => parent.Classes.Contains("markdownCodeQuote"))),
                "native quote chrome wraps only the code within that quote");
            for (var i = 0; i < cards.Length; i++)
            {
                Require(cards[i].Classes.Contains(expected[i].Closed ? "markdownCodeClosed" : "markdownCodeOpen") &&
                    cards[i].GetVisualDescendants().OfType<FindTextBlock>().Single().Text == expected[i].Text,
                    "native fence state and exact literal code survive CR/LF and quote boundaries");
            }
            Require(ThreadFind.VisibleMarkdownBlocks(source).SequenceEqual(expected.Select(item => item.Text)),
                "search sees exactly the same inert quoted code as the native renderer");
        }
    }
}
