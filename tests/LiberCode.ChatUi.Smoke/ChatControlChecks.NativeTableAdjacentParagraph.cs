using System.Xml.Linq;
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
    internal static void NativeTableAdjacentParagraph()
    {
        // Frozen ChatMarkdown.browser.test.tsx:838 middle-column → paragraph vector.
        const string source = "| Key | Pair | Note |\n| --- | --- | --- |\n| A1 | B1 | C1 |\n| A2 | B2 | C2 |\n\nAfter";
        const string expected = "|  | B1 | C1 |\n| --- | --- | --- |\n| A2 | B2 | C2 |\n\nAfter";
        const string sentinel = "untouched adjacent paragraph copy clipboard";
        var labels = new[] { "B1", "C1", "A2", "B2", "C2", "After" };
        var surface = new MarkdownBody { SourceText = source };
        var window = new Window { Width = 900, Height = 720, Content = surface };
        window.Show(); window.Activate();
        try
        {
            FindTextBlock[] Blocks() => surface.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0).ToArray();
            WaitFor(() => Blocks().Length == 10, "native table paragraph physical preflight: nine original cells and adjacent paragraph mounted");
            Pump(140);
            var blocks = Blocks();
            var selected = labels.Select(label => blocks.Single(b => (b.Text ?? b.Inlines?.Text) == label)).ToArray();
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native table paragraph clipboard.");
            var start = Position(selected[0], 0);
            var end = Position(selected[^1], labels[^1].Length);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Pump(75);
            Require(selected[0].IsFocused && selected.Select(b => b.SelectedText).SequenceEqual(labels) &&
                blocks.Except(selected).All(b => string.IsNullOrEmpty(b.SelectedText)) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "physical B1 to After range owns five table cells plus the paragraph, no earlier cell and no automatic clipboard write");
            Console.WriteLine("native table paragraph preflight: physical B1 to After exact six selected blocks, unselected cells clear, clipboard sentinel unchanged");
            var chord = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C);
            var modifier = chord.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
            window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
            Pump(75);
            var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            Require(!string.IsNullOrEmpty(copied) && copied != sentinel &&
                labels.All(label => copied.Contains(label, StringComparison.Ordinal)) &&
                !copied.Contains("A1", StringComparison.Ordinal) &&
                !copied.Contains("Key", StringComparison.Ordinal) && surface.SourceText == source,
                "Ctrl+C reaches exact visible selected values without copying an unselected cell or changing source");
            using var transfer = clipboard.TryGetDataAsync().GetAwaiter().GetResult();
            var html = transfer?.TryGetValueAsync(DataFormat.CreateStringPlatformFormat("text/html")).GetAwaiter().GetResult();
            Console.WriteLine($"native table paragraph observed: complete selected literal payload; exact markdown={copied == expected}, html={html is not null}");
            Require(copied == expected && html is not null,
                "native table paragraph red: the selected wrapped table and adjacent paragraph require exact Markdown and HTML");
            var fragment = XElement.Parse("<fragment>" + html + "</fragment>", LoadOptions.PreserveWhitespace);
            var elements = fragment.Elements().ToArray();
            Require(elements.Length == 2 && elements[0].Name.LocalName == "table" &&
                elements[1].Name.LocalName == "p" && elements[1].Value == "After" && !elements[1].HasElements,
                "HTML contains just one selected table and one ordinary adjacent paragraph");
            var table = elements[0];
            var rows = table.Descendants("tr").ToArray();
            Require(table.Element("thead") is null && rows.Length == 2 &&
                rows.All(row => row.Parent?.Name.LocalName == "tbody" &&
                    row.Elements().Count() == 3 &&
                    row.Elements().All(cell => cell.Name.LocalName == "td" && (string?)cell.Attribute("align") == "left")) &&
                rows.SelectMany(row => row.Elements()).Select(cell => cell.Value)
                    .SequenceEqual(new[] { "", "B1", "C1", "A2", "B2", "C2" }) &&
                surface.SourceText == source,
                "HTML contains the exact six table cells, one leading alignment blank, and original selected plain paragraph");
            Console.WriteLine("native table paragraph accepted: exact frozen Markdown plus six HTML cells and adjacent paragraph");

            Point Position(FindTextBlock block, int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var ownedCell = block.GetVisualAncestors().OfType<Border>().FirstOrDefault(border => ReferenceEquals(border.Child, block));
                var centerY = Math.Clamp(block.Padding.Top + caret.Center.Y, 0.5, block.Bounds.Height - 0.5);
                var guess = Math.Clamp(block.Padding.Left + caret.Left, 0.5, block.Bounds.Width - 0.5);
                var ys = new[] { centerY, block.Bounds.Height / 2 };
                var xSteps = (int)Math.Ceiling((block.Bounds.Width + 8) * 2);
                foreach (var y in ys)
                for (var step = 0; step <= xSteps; step++)
                foreach (var sign in step == 0 ? new[] { 1 } : new[] { -1, 1 })
                {
                    var x = guess + sign * step * 0.5;
                    if (x < -4 || x >= block.Bounds.Width + 4) continue;
                    var local = new Point(x, y);
                    var textPoint = local - new Point(block.Padding.Left, block.Padding.Top);
                    if (Math.Clamp(block.TextLayout.HitTestPoint(textPoint).TextPosition, 0,
                            block.Text?.Length ?? block.Inlines?.Text?.Length ?? 0) != offset ||
                        block.TranslatePoint(local, window) is not { } at) continue;
                    if (window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, block) ||
                        block.IsVisualAncestorOf(hit) || (ownedCell is not null && ReferenceEquals(hit, ownedCell))))
                        return at;
                }
                throw new InvalidOperationException($"No physical table paragraph hit maps to requested caret {offset} in {block.Bounds}.");
            }
        }
        finally { window.Close(); }
    }
}
