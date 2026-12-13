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
    // T3 markdown-clipboard.test.ts:317 (list) and :308. The text is inert.
    internal static async Task NativeListCodeSelection()
    {
        const string code = "import os\n\n\ndef main():";
        const string command = "printf 'hello\\n'";
        const string fence = "\u0060\u0060\u0060";
        const string source = "Before.\n\n1. Create it:\n   " + fence + "py\n   import os\n\n\n   def main():\n   " +
            fence + "\n\n" + fence + "sh\n" + command + "\n" + fence + "\n\nText after.";
        var body = new MarkdownBody { SourceText = source };
        var window = new Window { Width = 690, Height = 550, Content = body };
        window.Show();
        try
        {
            Pump(130);
            var blocks = body.GetVisualDescendants().OfType<FindTextBlock>().Where(x => x.IsEffectivelyVisible).ToArray();
            Require(blocks.Length == 5 && blocks[2].Classes.Contains("markdownCodeText") &&
                blocks[3].Classes.Contains("markdownCodeText"), "the same surface renders the nested and independent fences");
            var lead = blocks[1];
            var nested = blocks[2];
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            var shortcut = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C);
            var keys = shortcut.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;

            var plain = await DragCopy(blocks[3], 0, blocks[4], 1);
            Require(plain == command + "\n\nT", "a standalone command and one following letter exclude controls and other text");

            const string expected = "1. Create it:\n   import os\n\n\n   def main():";
            var forward = await DragCopy(lead, 0, nested, code.Length);
            Require(lead.SelectedText == "Create it:" && nested.SelectedText == code,
                "the real drag covers only the visible list sentence and complete code");
            var unindented = forward == "1. Create it:\n" + code;
            Require(forward == expected, $"List code selection lost hanging indent: unindented={unindented}.");
            Require(await DragCopy(nested, code.Length, lead, 0) == expected,
                "reverse drag includes the same list continuation without filling empty lines");
            Require(await DragCopy(lead, 7, nested, code.Length) == "it:\n" + code,
                "starting inside the prose does not imply a marker or extra indentation");
            Require(await DragCopy(nested, 0, nested, code.Length) == code,
                "a drag entirely inside the code copies just its original bytes");
            Require(await DragCopy(lead, 0, nested, 6) == "1. Create it:\nimport",
                "ending inside the code preserves the partial selection");
            var copy = nested.GetVisualAncestors().OfType<Border>().Single(b => b.Classes.Contains("markdownCodeBlock"))
                .GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("markdownCodeCopy"));
            Click(window, copy);
            Require(await clipboard.TryGetTextAsync() == code && body.SourceText == source,
                "the code button still copies only the unindented payload and no gesture edits the document");

            body.SourceText = "10. Next\n    " + fence + "text\n      indented\n    next  \n    " + fence;
            Pump(90);
            var wider = body.GetVisualDescendants().OfType<FindTextBlock>().Where(x => x.IsEffectivelyVisible).ToArray();
            Require(wider.Length == 2 && await DragCopy(wider[0], 0, wider[1], "  indented\nnext  ".Length) ==
                "10. Next\n      indented\n    next  ", "align after the displayed digits and keep literal spaces");

            async Task<string?> DragCopy(FindTextBlock from, int start, FindTextBlock to, int end)
            {
                var anchor = Position(from, start);
                var extent = Position(to, end);
                window.MouseMove(anchor);
                window.MouseDown(anchor, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(extent, RawInputModifiers.LeftMouseButton);
                window.MouseUp(extent, MouseButton.Left, RawInputModifiers.None);
                Pump(45);
                Require(from.IsFocused, "the headless mouse drag focuses its selectable text owner");
                await clipboard.SetTextAsync("before native drag copy");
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
        }
        finally { window.Close(); }
    }
}
