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
    private static void NativeMarkdownTableCellCopy()
    {
        const string source = "| Name | Role | Score |\n| --- | :---: | ---: |\n| Alice | Engineer | 10 |\n| Bob | Designer | 20 |";
        const string expected = "| Alice | Engineer |\n| --- | :---: |";
        const string sentinel = "untouched table copy clipboard";
        var surface = new MarkdownBody { SourceText = source };
        var window = new Window { Width = 900, Height = 720, Content = surface };
        window.Show();
        window.Activate();
        try
        {
            FindTextBlock[] Cells() => surface.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0).ToArray();
            WaitFor(() => Cells().Length == 9, "nine actual assistant table cells are mounted and laid out");
            Pump(140);
            var cells = Cells();
            var alice = cells.Single(b => (b.Text ?? b.Inlines?.Text) == "Alice");
            var engineer = cells.Single(b => (b.Text ?? b.Inlines?.Text) == "Engineer");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native table clipboard.");
            var start = Position(alice, 0);
            var end = Position(engineer, "Engineer".Length);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Drag(start, end);
            Require(alice.IsFocused && alice.SelectedText == "Alice" && engineer.SelectedText == "Engineer" &&
                cells.Where(cell => !ReferenceEquals(cell, alice) && !ReferenceEquals(cell, engineer))
                    .All(cell => string.IsNullOrEmpty(cell.SelectedText)) && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "the physically selected range owns exactly two neighboring rendered cells and has not copied them");
            Copy();
            var plain = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            Require(!string.IsNullOrEmpty(plain) && plain != sentinel,
                "native Copy returned actual selected cell data before checking its rich structure");
            var html = ReadHtml();
            Require(plain == expected && html is not null,
                "native table cell rich copy red: actual adjacent cells export their Markdown and HTML table slice");
            var fragment = XElement.Parse("<fragment>" + html + "</fragment>", LoadOptions.PreserveWhitespace);
            var table = fragment.Elements().Single(e => e.Name.LocalName == "table");
            var row = table.Descendants().Single(e => e.Name.LocalName == "tr");
            var exact = row.Elements().ToArray();
            Require(exact.Length == 2 && row.Parent?.Name.LocalName == "tbody" && exact.All(e => e.Name.LocalName == "td") &&
                exact.Select(e => e.Value).SequenceEqual(new[] { "Alice", "Engineer" }) &&
                exact[1].Attribute("align")?.Value == "center" && table.Descendants().Count(e => e.Name.LocalName is "td" or "th") == 2,
                "clipboard HTML contains the exact two selected cells, never table heading or sibling content");

            Pump(520);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Drag(start, Position(engineer, 0));
            Require(alice.SelectedText == "Alice" && string.IsNullOrEmpty(engineer.SelectedText) &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "stopping at the beginning of the next cell still selects only the first");
            Copy();
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "Alice" && ReadHtml() is null && surface.SourceText == source,
                "one-cell boundary copies only plain data without modifying the assistant table");

            Point Position(FindTextBlock block, int offset)
            {
                var caret = block.TextLayout.HitTestTextPosition(offset);
                var ownedCell = block.GetVisualAncestors().OfType<Border>().FirstOrDefault(border => ReferenceEquals(border.Child, block));
                var centerY = Math.Clamp(block.Padding.Top + caret.Center.Y, 0.5, block.Bounds.Height - 0.5);
                var guess = Math.Clamp(block.Padding.Left + caret.Left, 0.5, block.Bounds.Width - 0.5);
                var ys = new[] { centerY, block.Bounds.Height / 2 };
                var xSteps = (int)Math.Ceiling((block.Bounds.Width + 8) * 2);
                foreach (var y in ys)
                {
                    for (var step = 0; step <= xSteps; step++)
                    {
                        foreach (var sign in step == 0 ? new[] { 1 } : new[] { -1, 1 })
                        {
                            var x = guess + sign * step * 0.5;
                            if (x < -4 || x >= block.Bounds.Width + 4) continue;
                            var local = new Point(x, y);
                            var textPoint = local - new Point(block.Padding.Left, block.Padding.Top);
                            if (Math.Clamp(block.TextLayout.HitTestPoint(textPoint).TextPosition, 0, block.Text?.Length ?? block.Inlines?.Text?.Length ?? 0) != offset ||
                                block.TranslatePoint(local, window) is not { } at) continue;
                            if (window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, block) ||
                                block.IsVisualAncestorOf(hit) || (ownedCell is not null && ReferenceEquals(hit, ownedCell))))
                                return at;
                        }
                    }
                }
                throw new InvalidOperationException($"No physical table-cell hit maps to requested caret {offset} in {block.Bounds}.");
            }

            void Drag(Point from, Point to)
            {
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                Pump(75);
            }

            void Copy()
            {
                var chord = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C);
                var modifier = chord.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
                Pump(75);
            }

            string? ReadHtml()
            {
                using var transfer = clipboard.TryGetDataAsync().GetAwaiter().GetResult();
                return transfer is null ? null :
                    transfer.TryGetValueAsync(DataFormat.CreateStringPlatformFormat("text/html")).GetAwaiter().GetResult();
            }
        }
        finally { window.Close(); }
    }
}
