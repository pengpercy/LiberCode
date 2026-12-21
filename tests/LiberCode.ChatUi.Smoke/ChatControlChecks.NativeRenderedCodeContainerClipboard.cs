using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen markdown-clipboard.test.ts:308,317. These are mounted drags and platform clipboard reads.
    internal static async Task NativeRenderedCodeContainerClipboard()
    {
        await NativeListCodeSelection();
        const string command = @"printf 'hello\n'";
        const string prose = "T";
        const string commandSource = "```sh\n" + command + "\n```\n\n" + prose;
        const string expectedCommandCopy = command + "\n\n" + prose;
        const string longCode = "```js\na()\n\n\nb()  \n```";
        const string longSource = "Example:\n\n````text\n" + longCode + "\n````";
        const string quoteCode = "import os\n\n\ndef main():";
        const string quoteSource = "> Note:\n>\n> ```py\n> import os\n>\n>\n> def main():\n> ```";
        const string expectedQuote = "> Note:\n>\n> import os\n>\n>\n> def main():";
        var body = new MarkdownBody { SourceText = commandSource };
        var window = new Window { Width = 690, Height = 550, Content = body };
        window.Show();
        window.Activate();
        try
        {
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            var gesture = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(key => key.Key == Key.C);
            var keys = gesture.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            var commandBlocks = LayoutBlocks(prose, command, quoted: false, codeFirst: true);
            var commandForward = await DragCopy(commandBlocks[0], 0, commandBlocks[1], prose.Length);
            Require(commandBlocks[0].SelectedText == command && commandBlocks[1].SelectedText == prose,
                "the physical code-to-prose drag selected the exact command and following T");
            Require(commandForward == expectedCommandCopy,
                "native code then prose copy preserves the exact command and two newlines without the outer fence");
            var commandReverse = await DragCopy(commandBlocks[1], prose.Length, commandBlocks[0], 0);
            Require(commandBlocks[0].SelectedText == command && commandBlocks[1].SelectedText == prose,
                "the reverse physical drag selected the same complete command and following T");
            Require(commandReverse == expectedCommandCopy && body.SourceText == commandSource,
                "reverse code-prose copy emits identical unwrapped bytes and leaves the Markdown source unchanged");

            body.SourceText = longSource;
            var longBlocks = LayoutBlocks("Example:", longCode, quoted: false);
            Require(await DragCopy(longBlocks[0], 0, longBlocks[1], longCode.Length) == "Example:\n\n" + longCode &&
                longBlocks[0].SelectedText == "Example:" && longBlocks[1].SelectedText == longCode,
                "the physical longer fence copy preserves exactly both blank lines, the inner fence and two trailing spaces");
            Require(body.SourceText == longSource, "longer fence clipboard leaves the Markdown source intact");

            body.SourceText = quoteSource;
            var quoteBlocks = LayoutBlocks("Note:", quoteCode, quoted: true);
            Require(await DragCopy(quoteBlocks[1], 0, quoteBlocks[1], quoteCode.Length) == quoteCode,
                "the quoted code-only physical clipboard keeps its literal data and both blank lines");
            var forward = await DragCopy(quoteBlocks[0], 0, quoteBlocks[1], quoteCode.Length);
            Require((quoteBlocks[0].SelectedText is "Note:" or "> Note:" or "> Note:\n>") && quoteBlocks[1].SelectedText == quoteCode,
                "actual physical drag included the complete quote prose and quote code");
            Console.WriteLine("W1099 native preflight: exact list and longer-fence clipboard passed; mounted quote prose and both blank lines were selected.");
            Require(forward == expectedQuote,
                "W1099 red: copying mounted quote prose and its complete fence must prefix both blank code lines.");
            Require(await DragCopy(quoteBlocks[1], quoteCode.Length, quoteBlocks[0], 0) == expectedQuote,
                "reverse physical selection preserves the same quote and blank lines");
            var copy = quoteBlocks[1].GetVisualAncestors().OfType<Border>()
                .Single(border => border.Classes.Contains("markdownCodeBlock"))
                .GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("markdownCodeCopy"));
            Click(window, copy);
            Require(await clipboard.TryGetTextAsync() == quoteCode && body.SourceText == quoteSource,
                "the standalone code button still copies only the unprefixed code, without changing the source");
            // Mount the still-open quote, then append only the actual closing line.
            // Keep the paragraph, both empty lines and the code tail in the physical viewport.
            var streamingCode = string.Join('\n', new[] { "import os", "", "", "def main():" }
                .Concat(Enumerable.Range(1, 10).Select(i => $"value_{i} = {i}")));
            var streamingPrefix = "> Note:\n>\n> ```py\n" +
                string.Join('\n', streamingCode.Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
            body.IsStreamingReply = true;
            body.SourceText = streamingPrefix;
            LayoutBlocks("Note:", streamingCode, quoted: true);
            var closed = streamingPrefix + "\n> ```";
            body.SourceText = closed;
            var streamed = LayoutBlocks("Note:", streamingCode, quoted: true);
            var streamedCopy = await DragCopy(streamed[0], 0, streamed[1], streamingCode.Length);
            // Use a genuinely fresh top level: the first Window still owns the
            // streamed pointer selection and can defer updates on reused controls.
            var streamedWindow = window;
            var streamedBody = body;
            var streamedClipboard = clipboard;
            string? coldCopy;
            body = new MarkdownBody { SourceText = closed };
            window = new Window { Width = 690, Height = 550, Content = body };
            window.Show();
            window.Activate();
            try
            {
                Pump(120);
                clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing cold headless clipboard.");
                var cold = LayoutBlocks("Note:", streamingCode, quoted: true);
                coldCopy = await DragCopy(cold[0], 0, cold[1], streamingCode.Length);
                Require(cold[1].SelectedText == streamingCode && body.SourceText == closed,
                    "the fresh top level physically selected the complete cold fence without editing");
            }
            finally
            {
                window.Close();
                window = streamedWindow;
                body = streamedBody;
                clipboard = streamedClipboard;
            }
            var expectedStreamed = "> Note:\n>\n" +
                string.Join('\n', streamingCode.Split('\n').Select(line => line.Length == 0 ? ">" : "> " + line));
            Require(streamedCopy == expectedStreamed && coldCopy == expectedStreamed && body.SourceText == closed,
                "physical clipboard after streaming fence closure is exactly the cold render, including its quoted blanks");
            Console.WriteLine("W1099 native quote clipboard: list, quoted fence and longer fence preserved exact frozen blank lines.");

            FindTextBlock[] LayoutBlocks(string lead, string code, bool quoted, bool codeFirst = false)
            {
                FindTextBlock[] blocks = [];
                WaitFor(() =>
                {
                    blocks = body.GetVisualDescendants().OfType<FindTextBlock>()
                        .Where(block => block.IsEffectivelyVisible && block.Bounds.Width > 0 && block.Bounds.Height > 0).ToArray();
                    if (blocks.Length != 2) return false;
                    var proseBlock = blocks[codeFirst ? 1 : 0];
                    var codeBlock = blocks[codeFirst ? 0 : 1];
                    return (VisibleText(proseBlock) == lead || quoted &&
                        (VisibleText(proseBlock) == "> " + lead || VisibleText(proseBlock) == "> " + lead + "\n>")) &&
                        VisibleText(codeBlock) == code && codeBlock.Classes.Contains("markdownCodeText") &&
                        codeBlock.GetVisualAncestors().OfType<Border>().Any(border => border.Classes.Contains("markdownCodeQuote")) == quoted;
                }, "real prose and inert code controls have mounted in source order with the correct quote ownership");
                return blocks;
            }

            async Task<string?> DragCopy(FindTextBlock from, int start, FindTextBlock to, int end)
            {
                var anchor = Position(from, start);
                var extent = Position(to, end);
                window.MouseMove(anchor);
                window.MouseDown(anchor, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(extent, RawInputModifiers.LeftMouseButton);
                window.MouseUp(extent, MouseButton.Left, RawInputModifiers.None);
                Pump(45);
                Require(from.IsFocused, "native mouse selection focuses the mounted text owner");
                await clipboard.SetTextAsync("before mounted container copy");
                window.KeyPress(Key.C, keys, PhysicalKey.C, null);
                window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                Pump(45);
                return await clipboard.TryGetTextAsync();
            }

            Point Position(FindTextBlock block, int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var point = new Point(block.Padding.Left + caret.Left + (offset == 0 ? 1 : -1),
                    block.Padding.Top + caret.Center.Y);
                return block.TranslatePoint(point, window) ?? throw new InvalidOperationException("Detached selection owner.");
            }

            static string VisibleText(FindTextBlock block) => block.Text ?? block.Inlines?.Text ?? "";
        }
        finally { window.Close(); }
    }
}
