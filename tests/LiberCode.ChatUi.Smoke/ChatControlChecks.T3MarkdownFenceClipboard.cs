using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task T3NativeMarkdownFenceClipboard()
    {
        // Frozen T3 MarkdownCodeBlock.browser.test.tsx:9–27: inert payload only.
        const string oneLine = "sudo pacman -S patchelf";
        const string trailing = "  sample text  \n\n  next line\n";
        var body = new MarkdownBody
        {
            SourceText = "```bash\n" + oneLine + "\n```\n\n```text\n" + trailing + "\n```"
        };
        var window = new Window { Width = 650, Height = 520, Content = body };
        window.Show();
        try
        {
            Pump(160);
            var cards = body.GetVisualDescendants().OfType<Border>()
                .Where(card => card.Classes.Contains("markdownCodeBlock")).ToArray();
            Require(cards.Length == 2, "each displayed fence has a distinct native clipboard button");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            await clipboard.SetTextAsync("before a code copy");

            Click(window, CopyButton(cards[0]));
            Require(await clipboard.TryGetTextAsync() == oneLine,
                "copying the closed command fence omits its structural final newline");

            var wrap = cards[1].GetVisualDescendants().OfType<ToggleButton>()
                .Single(button => button.Classes.Contains("markdownCodeWrap"));
            Click(window, wrap);
            Require(wrap.IsChecked == true && await clipboard.TryGetTextAsync() == oneLine,
                "wrapping a different code block does not implicitly copy or rewrite clipboard content");
            Click(window, CopyButton(cards[1]));
            Require(await clipboard.TryGetTextAsync() == trailing,
                "copy omits only the fence boundary, retaining source indentation, spaces, and interior/trailing blank lines");
        }
        finally { window.Close(); }

        static Button CopyButton(Border fence) => fence.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Classes.Contains("markdownCodeCopy"));
    }
}
