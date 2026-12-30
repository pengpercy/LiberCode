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
            CheckCompleteTable();
            CheckWrappedRows();
            CheckHeaderBoundary();

            void CheckHeaderBoundary()
            {
                const string frozen = "| Name | Role | Score |\n| :--- | :---: | ---: |\n| Alice | Engineer | 10 |\n| Bob | Designer | 20 |";
                const string expectedHeader = "| Name | Role | Score |\n| --- | :---: | ---: |";
                string[] labels = ["Name", "Role", "Score", "Alice", "Engineer", "10", "Bob", "Designer", "20"];
                var previous = Cells();
                Pump(520);
                surface.SourceText = frozen;
                WaitFor(() => Cells() is { Length: 9 } current &&
                    current.All(cell => !previous.Contains(cell)) &&
                    labels.All(label => current.Count(cell => (cell.Text ?? cell.Inlines?.Text) == label) == 1),
                    "the exact frozen first-column alignment remounts all nine owned table cells");
                var visible = Cells();
                var ordered = labels.Select(label => visible.Single(cell => (cell.Text ?? cell.Inlines?.Text) == label)).ToArray();
                var borders = ordered.Select(cell => cell.GetVisualParent() as Border).ToArray();
                Require(borders.All(border => border is not null) &&
                    borders[0]?.GetVisualParent() is Grid grid &&
                    borders.Select((border, index) => border is not null &&
                        ReferenceEquals(border.Child, ordered[index]) && ReferenceEquals(border.GetVisualParent(), grid) &&
                        Grid.GetRow(border) == index / 3 && Grid.GetColumn(border) == index % 3).All(owned => owned),
                    "the exact source labels belong to their real header and data row grid positions");
                var start = Position(ordered[0], 0);
                var end = Position(ordered[3], 0);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Drag(start, end);
                Require(ordered[0].IsFocused &&
                    ordered.Take(3).Select(cell => cell.SelectedText).SequenceEqual(labels.Take(3)) &&
                    ordered.Skip(3).All(cell => string.IsNullOrEmpty(cell.SelectedText)) &&
                    ordered[3].SelectionStart == 0 && ordered[3].SelectionEnd == 0 &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && surface.SourceText == frozen,
                    "physical Name caret zero to Alice caret zero selects exactly three header cells, no data content or early copy");
                Copy();
                var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                var payload = ReadHtml();
                Console.WriteLine($"Native table header boundary: copiedExact={copied == expectedHeader}, htmlPresent={payload is not null}, sourceExact={surface.SourceText == frozen}.");
                Require(copied == expectedHeader && payload is not null,
                    "the physical next-row zero boundary copies only the aligned frozen header Markdown and HTML");
                var fragment = XElement.Parse("<fragment>" + payload + "</fragment>", LoadOptions.PreserveWhitespace);
                var table = fragment.Elements().Single(element => element.Name.LocalName == "table");
                var row = table.Descendants("tr").Single();
                var exact = row.Elements().ToArray();
                Require(row.Parent?.Name.LocalName == "thead" && exact.Length == 3 &&
                    exact.All(cell => cell.Name.LocalName == "th") &&
                    exact.Select(cell => cell.Value).SequenceEqual(labels.Take(3)) &&
                    exact.Select(cell => (string?)cell.Attribute("align")).SequenceEqual(new[] { "left", "center", "right" }) &&
                    table.Descendants().Count(cell => cell.Name.LocalName is "th" or "td") == 3 &&
                    surface.SourceText == frozen,
                    "actual HTML contains exactly one header row and three aligned selected cells, no Alice or other selected source mutation");
                Console.WriteLine("Native table header boundary accepted: physical Name→Alice zero caret exact Markdown and three HTML header cells; raw source unchanged.");
            }

            void CheckWrappedRows()
            {
                const string expectedText = "|  | Engineer | 10 |\n| --- | :---: | ---: |\n| Bob | Designer | 20 |";
                var labels = new[] { "Engineer", "10", "Bob", "Designer", "20" };
                var actual = Cells();
                var selected = labels.Select(label => actual.Single(cell => (cell.Text ?? cell.Inlines?.Text) == label)).ToArray();
                Pump(520);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Drag(Position(selected[0], 0), Position(selected[^1], labels[^1].Length));
                Require(selected[0].IsFocused && selected.Select(cell => cell.SelectedText).SequenceEqual(labels) &&
                    actual.Except(selected).All(cell => string.IsNullOrEmpty(cell.SelectedText)) &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "a physical cross-row range selects exactly five values and does not copy before Ctrl+C");
                Copy();
                var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                var payload = ReadHtml();
                Require(!string.IsNullOrEmpty(copied) && copied != sentinel, "native Copy reached the selected cells");
                Require(copied == expectedText && payload is not null,
                    "native table cross-row copy old red: the physically selected cells need an aligned table with an empty leading cell");
                var root = XElement.Parse("<fragment>" + payload + "</fragment>", LoadOptions.PreserveWhitespace);
                var table = root.Elements().Single(element => element.Name.LocalName == "table");
                var rows = table.Descendants("tr").ToArray();
                var columns = new[] { "left", "center", "right" };
                Require(rows.Length == 2 && rows.All(row => row.Elements().Count() == 3) &&
                    rows.All(row => row.Elements().Select(cell => (string?)cell.Attribute("align")).SequenceEqual(columns)) &&
                    rows.SelectMany(row => row.Elements()).Select(cell => cell.Value)
                        .SequenceEqual(new[] { "", "Engineer", "10", "Bob", "Designer", "20" }) &&
                    table.Element("thead") is null && surface.SourceText == source,
                    "the actual clipboard has only the selected data, one blank alignment cell, no invented header and unchanged source");
            }

            void CheckCompleteTable()
            {
                const string allText = "| Name | Role | Score |\n| --- | :---: | ---: |\n| Alice | Engineer | 10 |\n| Bob | Designer | 20 |";
                var expectedLabels = new[] { "Name", "Role", "Score", "Alice", "Engineer", "10", "Bob", "Designer", "20" };
                var visible = Cells();
                var ordered = expectedLabels.Select(label => visible.Single(cell => (cell.Text ?? cell.Inlines?.Text) == label)).ToArray();
                Pump(520);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Drag(Position(ordered[0], 0), Position(ordered[^1], expectedLabels[^1].Length));
                Require(ordered[0].IsFocused && ordered.Select(cell => cell.SelectedText).SequenceEqual(expectedLabels) &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "physical range selects each of the nine actual table cells without copying by itself");
                Copy();
                var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                Require(!string.IsNullOrEmpty(copied) && copied != sentinel, "native Copy produced actual text before the rich table check");
                var payload = ReadHtml();
                Require(copied == allText && payload is not null,
                    "native complete table rich copy red: a physical whole-table range exports all chosen rows and column alignment");
                var root = XElement.Parse("<fragment>" + payload + "</fragment>", LoadOptions.PreserveWhitespace);
                var table = root.Elements().Single(element => element.Name.LocalName == "table");
                var headline = table.Element("thead")?.Elements("tr").SingleOrDefault();
                var body = table.Element("tbody")?.Elements("tr").ToArray();
                Require(headline is not null && body is { Length: 2 } &&
                    headline.Elements().Count() == 3 && headline.Elements().All(cell => cell.Name.LocalName == "th") &&
                    body.All(row => row.Elements().Count() == 3 && row.Elements().All(cell => cell.Name.LocalName == "td")),
                    "HTML has one real header row and exactly two complete body rows");
                var rendered = new[] { headline! }.Concat(body!).ToArray();
                var alignment = new[] { "left", "center", "right" };
                Require(table.Descendants("tr").Count() == 3 &&
                    rendered.SelectMany(row => row.Elements()).Select(cell => cell.Value).SequenceEqual(expectedLabels) &&
                    rendered.All(row => row.Elements().Select(cell => (string?)cell.Attribute("align")).SequenceEqual(alignment)) &&
                    surface.SourceText == source,
                    "exact rows and column alignment are copied without modifying source or adding other cells");
            }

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
