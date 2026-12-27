using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTableTrailingEmptyCell()
    {
        const string source = "| Item | Note |\n| --- | --- |\n| Alpha |  |";
        const string ragged = "| Item | Note |\n| --- | --- |\n| Alpha |";
        const string sentinel = "untouched trailing-cell clipboard";
        Check(source, explicitBlank: true);
        Check(ragged, explicitBlank: false);
        Console.WriteLine("native trailing table blank accepted: exact four cells, no synthetic padded cell, wrong release or keyboard endpoint");

        static void Check(string text, bool explicitBlank)
        {
            var surface = new MarkdownBody { SourceText = text };
            var window = new Window { Width = 900, Height = 720, Content = surface };
            window.Show();
            window.Activate();
            try
            {
                Border[] Cells() => surface.GetVisualDescendants().OfType<Border>()
                    .Where(b => b.Child is FindTextBlock && b.GetVisualParent() is Grid &&
                        b.IsEffectivelyVisible && b.Bounds.Width >= 72 && b.Bounds.Height > 0).ToArray();
                WaitFor(() => Cells().Length == 4, "four actual table cell borders are mounted and laid out");
                Pump(140);
                var borders = Cells();
                var grid = borders[0].GetVisualParent();
                Require(grid is Grid && borders.All(b => ReferenceEquals(grid, b.GetVisualParent())),
                    "the four cells share one actual mounted table");
                var cells = borders.OrderBy(Grid.GetRow).ThenBy(Grid.GetColumn)
                    .Select(b => (FindTextBlock)b.Child!).ToArray();
                var blank = borders.Single(b => Grid.GetRow(b) == 1 && Grid.GetColumn(b) == 1);
                var labels = new[] { "Item", "Note", "Alpha" };
                Require(cells.Take(3).Select(b => b.Text ?? b.Inlines?.Text).SequenceEqual(labels) &&
                    string.IsNullOrEmpty(cells[3].Text ?? cells[3].Inlines?.Text) &&
                    ReferenceEquals(blank.Child, cells[3]), "the actual bottom-right cell has no visible text");
                var start = Start(cells[0]);
                var end = BlankHit(blank, cells[3]);
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native trailing table clipboard.");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
                Pump(75);
                Require(cells[0].IsFocused && cells.Take(3).Select(b => b.SelectedText).SequenceEqual(labels) &&
                    string.IsNullOrEmpty(cells[3].SelectedText) &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "the physical blank-cell hit selects the three literal labels, does not copy automatically");
                if (explicitBlank)
                    Console.WriteLine("native trailing table blank preflight: actual mounted bottom-right hit, three exact selected labels, clipboard sentinel");
                Shortcut(Key.C, PhysicalKey.C);
                var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                var html = ReadHtml();
                Require(!string.IsNullOrEmpty(copied) && copied != sentinel &&
                    labels.All(label => copied.Contains(label, StringComparison.Ordinal)) && surface.SourceText == text,
                    "actual native copy includes the selected literal values and leaves the source unchanged");
                if (explicitBlank)
                {
                    Require(copied == text && html is not null,
                        "native trailing table blank red: physical explicit empty endpoint requires exact Markdown and HTML");
                    var root = XElement.Parse("<fragment>" + html + "</fragment>", LoadOptions.PreserveWhitespace);
                    var table = root.Elements().Single();
                    var rows = table.Descendants("tr").ToArray();
                    Require(table.Name.LocalName == "table" && rows.Length == 2 &&
                        rows[0].Parent?.Name.LocalName == "thead" && rows[1].Parent?.Name.LocalName == "tbody" &&
                        rows.All(row => row.Elements().Count() == 2) &&
                        rows[0].Elements().All(c => c.Name.LocalName == "th") &&
                        rows[1].Elements().All(c => c.Name.LocalName == "td") &&
                        rows.SelectMany(row => row.Elements()).Select(c => c.Value)
                            .SequenceEqual(new[] { "Item", "Note", "Alpha", "" }),
                        "HTML has the exact two headers and two data cells including one actual empty cell");
                    clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                    Shortcut(Key.A, PhysicalKey.A);
                    Shortcut(Key.C, PhysicalKey.C);
                    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() != sentinel &&
                        ReadHtml() is null && surface.SourceText == text,
                        "keyboard select-all does not reuse a physical blank-cell endpoint witness");
                    // Release at a different physical point without another
                    // move: a stale last-move blank witness is not sufficient.
                    Pump(550);
                    clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                    var wrong = Start(cells[2]);
                    var movesAfterBlank = 0;
                    var releasedElsewhere = false;
                    void Moved(object? sender, PointerEventArgs args) => movesAfterBlank++;
                    void Released(object? sender, PointerReleasedEventArgs args)
                    {
                        releasedElsewhere = ReferenceEquals(args.Pointer.Captured, cells[0]) &&
                            window.InputHitTest(args.GetPosition(window)) is Visual hit &&
                            (ReferenceEquals(hit, cells[2]) || ReferenceEquals(hit, cells[2].GetVisualParent()));
                    }
                    window.MouseMove(start);
                    window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                    window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                    Require(cells.Take(3).Select(b => b.SelectedText).SequenceEqual(labels),
                        "the physical held drag reached all three literals before the wrong release");
                    cells[0].AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
                    cells[0].AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
                    try { window.MouseUp(wrong, MouseButton.Left, RawInputModifiers.None); }
                    finally
                    {
                        cells[0].RemoveHandler(InputElement.PointerMovedEvent, Moved);
                        cells[0].RemoveHandler(InputElement.PointerReleasedEvent, Released);
                    }
                    Pump(75);
                    Require(releasedElsewhere && movesAfterBlank == 0 && cells[0].IsFocused &&
                        cells.Take(3).Select(b => b.SelectedText).SequenceEqual(labels) &&
                        clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                        "actual captured release hit Alpha with no intervening move or copied text");
                    Shortcut(Key.C, PhysicalKey.C);
                    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() is { } plain &&
                        plain != sentinel && labels.All(label => plain.Contains(label, StringComparison.Ordinal)) &&
                        ReadHtml() is null && surface.SourceText == text,
                        "wrong physical release location cannot retain the earlier rich blank endpoint");
                    Console.WriteLine("native trailing table blank release refused: actual captured Alpha release without a new move preserves plain selection");
                }
                else Require(html is null, "a physically hit synthesized padding cell in a ragged row stays plain");

                Point Start(FindTextBlock block)
                {
                    var layout = block.TextLayout.HitTestTextPosition(0);
                    var y = Math.Clamp(block.Padding.Top + layout.Center.Y, 0.5, block.Bounds.Height - 0.5);
                    for (var x = 0.5; x < block.Bounds.Width; x += 0.5)
                    {
                        var local = new Point(x, y);
                        if (block.TextLayout.HitTestPoint(local - new Point(block.Padding.Left, block.Padding.Top)).TextPosition == 0 &&
                            block.TranslatePoint(local, window) is { } at &&
                            window.InputHitTest(at) is Visual hit &&
                            (ReferenceEquals(hit, block) || ReferenceEquals(hit, block.GetVisualParent())))
                            return at;
                    }
                    throw new InvalidOperationException("No physical Item start caret hit.");
                }

                Point BlankHit(Border border, FindTextBlock block)
                {
                    // Check actual platform hit testing at candidate points in
                    // the mounted cell. Never infer the endpoint from a nearby cell.
                    foreach (var y in new[] { border.Bounds.Height / 2, border.Bounds.Height - 0.5, 0.5 })
                    for (var x = border.Bounds.Width - 0.5; x > 0; x -= 0.5)
                    {
                        if (border.TranslatePoint(new Point(x, y), window) is { } at &&
                            window.InputHitTest(at) is Visual hit &&
                            (ReferenceEquals(hit, block) || ReferenceEquals(hit, border))) return at;
                    }
                    throw new InvalidOperationException("No exact physical mounted empty-cell hit; geometry preflight failed.");
                }

                void Shortcut(Key key, PhysicalKey physical)
                {
                    var config = Application.Current!.PlatformSettings!.HotkeyConfiguration;
                    var chord = (key == Key.C ? config.Copy : config.SelectAll).First(g => g.Key == key);
                    var modifier = chord.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(key, modifier, physical, null);
                    window.KeyRelease(key, modifier, physical, null);
                    Pump(75);
                }

                string? ReadHtml()
                {
                    using var transfer = clipboard.TryGetDataAsync().GetAwaiter().GetResult();
                    return transfer?.TryGetValueAsync(DataFormat.CreateStringPlatformFormat("text/html")).GetAwaiter().GetResult();
                }
            }
            finally { window.Close(); }
        }
    }
}
