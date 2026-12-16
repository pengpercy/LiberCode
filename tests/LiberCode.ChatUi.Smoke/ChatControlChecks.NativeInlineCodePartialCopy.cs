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
    // Frozen ChatMarkdown.browser.test.tsx:757. Real hit-tested selection
    // uses the native Copy chord; do not assign the control's selection offsets.
    internal static async Task NativeInlineCodePartialCopy()
    {
        const string source = "Read `items[0]*_x` and a*b*c.";
        const string code = "items[0]*_x", prefix = "items[0]*_", sentinel = "before native copy";
        var markdown = new MarkdownBody { SourceText = source };
        var window = new Window { Width = 700, Height = 250, Content = markdown };
        window.Show();
        window.Activate();
        try
        {
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing clipboard.");
            var shortcut = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(x => x.Key == Key.C);
            var keys = shortcut.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            TextBlock? Label() => markdown.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t =>
                t.IsEffectivelyVisible && t.Text == code && t.Bounds.Width > 0 && t.Bounds.Height > 0);
            WaitFor(() => Label() is not null, "real native inline code pill is mounted and laid out");
            var pill = Label()!;
            var paragraph = pill.GetVisualAncestors().OfType<FindTextBlock>().Single();
            Require(await DragCopy(pill, 0, pill, prefix.Length) == prefix,
                "W1045 red: dragging over only part of the mounted inline code must copy its exact literal prefix.");
            Require(pill is SelectableTextBlock { IsFocused: true } && !paragraph.IsFocused,
                "partial native code selection belongs to the pill, not the surrounding paragraph");
            Require(await DragCopy(pill, prefix.Length, pill, 0) == prefix,
                "reverse drag and native copy keep the exact same literal code prefix");
            Require(await DragCopy(pill, 0, pill, code.Length) == code,
                "whole pill copies the exact raw code without quoting or escapes");
            Require(await DragCopy(paragraph, 0, paragraph, 11) == "Read items[0]*_x and " && markdown.SourceText == source,
                "cross-pill native paragraph selection retains whole literal slot and adjacent prose");
            Console.WriteLine("Native inline code copy: exact forward and reverse partial selection, whole pill, and surrounding prose.");

            async Task<string?> DragCopy(TextBlock from, int start, TextBlock to, int end)
            {
                await clipboard.SetTextAsync(sentinel);
                Pump(520);
                var anchor = Position(from, start);
                var extent = Position(to, end);
                window.MouseMove(anchor);
                window.MouseDown(anchor, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(extent, RawInputModifiers.LeftMouseButton);
                window.MouseUp(extent, MouseButton.Left, RawInputModifiers.None);
                Pump(45);
                window.KeyPress(Key.C, keys, PhysicalKey.C, null);
                window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                Pump(65);
                return await clipboard.TryGetTextAsync();
            }

            Point Position(TextBlock block, int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var point = new Point(block.Padding.Left + caret.Left + (offset == 0 ? 1 : -0.5),
                    block.Padding.Top + caret.Center.Y);
                return block.TranslatePoint(point, window) ?? throw new InvalidOperationException("Detached native selection owner.");
            }
        }
        finally { window.Close(); }
    }
}
