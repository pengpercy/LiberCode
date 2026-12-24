using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTableAdjacentParagraphBoundaries()
    {
        Check("partial", "After", 3, "Aft", false);
        Check("rich", "**After**", 5, "After", false);
        Check("intervening", "## Bridge\n\nAfter", 5, "After", true);
        Console.WriteLine("native table paragraph boundaries accepted: partial, rich and intervening selection remain literal plain clipboard");

        static void Check(string kind, string tail, int endpoint, string last, bool bridge)
        {
            const string prefix = "| Key | Pair | Note |\n| --- | --- | --- |\n| A1 | B1 | C1 |\n| A2 | B2 | C2 |\n\n";
            const string sentinel = "untouched table paragraph negative clipboard";
            var source = prefix + tail;
            var surface = new MarkdownBody { SourceText = source };
            var window = new Window { Width = 900, Height = 720, Content = surface };
            window.Show(); window.Activate();
            try
            {
                FindTextBlock[] Blocks() => surface.GetVisualDescendants().OfType<FindTextBlock>()
                    .Where(b => b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0).ToArray();
                WaitFor(() => Blocks().Length == (bridge ? 11 : 10), "table paragraph boundary original controls mounted");
                Pump(140);
                var blocks = Blocks();
                var values = new[] { "B1", "C1", "A2", "B2", "C2" };
                var cells = values.Select(value => blocks.Single(b => (b.Text ?? b.Inlines?.Text) == value)).ToArray();
                var after = blocks.Single(b => (b.Text ?? b.Inlines?.Text) == "After");
                if (kind == "rich")
                    Require(after.Inlines?.OfType<Run>().Any(run => run.FontWeight != FontWeight.Normal) == true,
                        "rich negative uses a genuinely formatted visible paragraph");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native negative clipboard.");
                var from = Position(cells[0], 0);
                var to = Position(after, endpoint);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                Pump(75);
                var selected = cells.Append(after).ToList();
                if (bridge) selected.Add(blocks.Single(b => (b.Text ?? b.Inlines?.Text) == "Bridge"));
                Require(cells[0].IsFocused && cells.Select(cell => cell.SelectedText).SequenceEqual(values) &&
                    after.SelectedText == last && (!bridge || selected[^1].SelectedText == "Bridge") &&
                    blocks.Except(selected).All(block => string.IsNullOrEmpty(block.SelectedText)) &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "boundary physical range selects exactly the intended visible cells and endpoint, no automatic copy");
                var chord = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C);
                var modifier = chord.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
                Pump(75);
                var literal = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                using var transfer = clipboard.TryGetDataAsync().GetAwaiter().GetResult();
                var html = transfer?.TryGetValueAsync(DataFormat.CreateStringPlatformFormat("text/html")).GetAwaiter().GetResult();
                Require(!string.IsNullOrEmpty(literal) && literal != sentinel &&
                    values.All(value => literal.Contains(value, StringComparison.Ordinal)) &&
                    literal.EndsWith(last, StringComparison.Ordinal) &&
                    (kind != "partial" || !literal.Contains("After", StringComparison.Ordinal)) &&
                    (!bridge || literal.Contains("Bridge", StringComparison.Ordinal)) &&
                    !literal.Contains("A1", StringComparison.Ordinal) && html is null && surface.SourceText == source,
                    "actual native negative copy retains only selected text and no rich HTML");
                Console.WriteLine($"native table paragraph boundary {kind}: actual pointer range and plain copy preserved");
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
}
