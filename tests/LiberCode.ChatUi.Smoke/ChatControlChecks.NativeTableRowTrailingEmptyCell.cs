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
    // Native-only adjacent gesture on the frozen table literal. The exact
    // header-to-blank upstream vector is already covered by the existing
    // NativeTableTrailingEmptyCell. No new frozen mapping or browser claim.
    internal static void NativeTableRowTrailingEmptyCell()
    {
        Require(OperatingSystem.IsLinux(), "native Linux table row selection fixture");
        const string source = "| Item | Note |\n| --- | --- |\n| Alpha |  |";
        const string ragged = "| Item | Note |\n| --- | --- |\n| Alpha |";
        const string expected = "| Alpha |  |\n| --- | --- |";
        const string sentinel = "untouched row trailing-cell clipboard";

        Check(ragged, "ragged");
        Check(source, "partial");
        Check(source, "wrong-release");
        Check(source, "keyboard");
        Console.WriteLine("Native row trailing blank controls: actual ragged, partial anchor, wrong captured release and keyboard selection retain plain copy.");
        Check(source, "target");

        static void Check(string text, string mode)
        {
            var explicitBlank = mode != "ragged";
            var offset = mode == "partial" ? 1 : 0;
            var selectedText = "Alpha"[offset..];
            var surface = new MarkdownBody { SourceText = text };
            var window = new Window { Width = 900, Height = 720, Content = surface };
            window.Show();
            window.Activate();
            try
            {
                Border[] Cells() => surface.GetVisualDescendants().OfType<Border>()
                    .Where(b => b.Child is FindTextBlock && b.GetVisualParent() is Grid &&
                        b.IsEffectivelyVisible && b.Bounds.Width >= 72 && b.Bounds.Height > 0)
                    .OrderBy(Grid.GetRow).ThenBy(Grid.GetColumn).ToArray();
                WaitFor(() => Cells().Length == 4, "four actual table cell borders are mounted and laid out");
                Pump(550);
                var borders = Cells();
                var grid = borders[0].GetVisualParent() as Grid ??
                    throw new InvalidOperationException("Missing actual native table grid.");
                var cells = borders.Select(b => (FindTextBlock)b.Child!).ToArray();
                var alpha = cells[2];
                var blank = cells[3];
                var blankBorder = borders[3];
                Require(OwnsLiteral() && blank.RichTableCell?.ExplicitTrailingBlank == explicitBlank &&
                    blank.TextLength == 0 && blank.Inlines is { Count: 0 } && alpha.TextLength == 5 &&
                    !surface.InertAttachment,
                    "actual complete ordinary table exposes exact data row and explicit-vs-padded blank distinction");
                var clipboard = window.Clipboard ??
                    throw new InvalidOperationException("Missing native row trailing table clipboard.");
                var start = Position(alpha, offset);
                var end = BlankHit(blankBorder, blank);
                var release = mode == "wrong-release" ? Position(alpha, 0) : end;
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Require(ReadHtml() is null, "isolated sentinel starts without a rich clipboard payload");

                IPointer? dragPointer = null;
                var measuredBlankMove = false;
                void Moving(object? sender, PointerEventArgs args)
                {
                    if (ReferenceEquals(args.Pointer.Captured, alpha) &&
                        args.GetCurrentPoint(alpha).Properties.IsLeftButtonPressed &&
                        window.InputHitTest(args.GetPosition(window)) is Visual hit &&
                        (ReferenceEquals(hit, blank) || ReferenceEquals(hit, blankBorder)))
                    {
                        dragPointer = args.Pointer;
                        measuredBlankMove = true;
                    }
                }

                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                Require(alpha.IsFocused && alpha.IsSelectingText && alpha.SelectionStart == offset &&
                    alpha.SelectionEnd == offset && OwnsLiteral(),
                    "the actual Alpha caret owns this exact physical pointer start, not a header or synthetic selection");
                alpha.AddHandler(InputElement.PointerMovedEvent, Moving, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { window.MouseMove(end, RawInputModifiers.LeftMouseButton); }
                finally { alpha.RemoveHandler(InputElement.PointerMovedEvent, Moving); }
                Require(measuredBlankMove && dragPointer is not null && SelectedExact() &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "actual captured held movement reached the empty mounted cell and selected only the data-row source");

                var movesAfterBlank = 0;
                var exactRelease = false;
                void Moved(object? sender, PointerEventArgs args) => movesAfterBlank++;
                void Released(object? sender, PointerReleasedEventArgs args)
                {
                    if (!ReferenceEquals(args.Pointer, dragPointer) ||
                        !ReferenceEquals(args.Pointer.Captured, alpha) ||
                        args.InitialPressMouseButton != MouseButton.Left ||
                        window.InputHitTest(args.GetPosition(window)) is not Visual hit)
                        return;
                    exactRelease = mode == "wrong-release"
                        ? ReferenceEquals(hit, alpha) || ReferenceEquals(hit, borders[2])
                        : ReferenceEquals(hit, blank) || ReferenceEquals(hit, blankBorder);
                }
                alpha.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel, handledEventsToo: true);
                alpha.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel, handledEventsToo: true);
                try { window.MouseUp(release, MouseButton.Left, RawInputModifiers.None); }
                finally
                {
                    alpha.RemoveHandler(InputElement.PointerMovedEvent, Moved);
                    alpha.RemoveHandler(InputElement.PointerReleasedEvent, Released);
                }
                Pump(75);
                Require(exactRelease && movesAfterBlank == 0 && !alpha.IsSelectingText && SelectedExact() &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "actual physical captured release hit its exact measured cell without a new move, source or clipboard mutation");

                if (mode == "keyboard")
                {
                    // A new keyboard selection must not reuse this physical
                    // endpoint receipt, including after row-only support.
                    Shortcut(Key.A, PhysicalKey.A);
                    Require(cells.Take(3).Select(block => block.SelectedText)
                        .SequenceEqual(new[] { "Item", "Note", "Alpha" }) &&
                        string.IsNullOrEmpty(blank.SelectedText) && OwnsLiteral() &&
                        clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                        "ordinary physical select-all replaces the exact row-only range without copying");
                    Shortcut(Key.C, PhysicalKey.C);
                    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() is { } keyboard &&
                        new[] { "Item", "Note", "Alpha" }.All(label => keyboard.Contains(label, StringComparison.Ordinal)) &&
                        keyboard != sentinel && ReadHtml() is null && OwnsLiteral(),
                        "keyboard select-all never reuses a physical explicit row blank receipt");
                    return;
                }

                if (mode == "target")
                    Console.WriteLine("Native row trailing blank preflight: actual Alpha caret zero, captured blank hit and same-point release, exact row-only selection, original source and clipboard unchanged.");
                Shortcut(Key.C, PhysicalKey.C);
                var copied = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                var html = ReadHtml();
                Require(!string.IsNullOrEmpty(copied) && copied != sentinel && SelectedExact(),
                    "actual physical copy reached only the exact selected data-row source without modifying it");
                if (mode != "target")
                {
                    Require(copied == selectedText && html is null,
                        "unowned ragged, partial anchor or wrong release endpoint remains exact plain selected text: " + mode);
                    return;
                }

                if (copied == "Alpha" && html is null)
                    Console.WriteLine("Native row trailing blank old outcome: actual full data-row selection copied Alpha without the explicitly hit empty Note cell or HTML.");
                Require(copied == expected && html is not null,
                    "Native row trailing blank regression: actual Alpha-to-explicit-empty-Note whole data row must copy the exact two-cell Markdown and HTML");
                var root = XElement.Parse("<fragment>" + html + "</fragment>", LoadOptions.PreserveWhitespace);
                var table = root.Elements().Single();
                var rows = table.Descendants("tr").ToArray();
                Require(table.Name.LocalName == "table" && table.Element("thead") is null &&
                    rows.Length == 1 && rows[0].Parent?.Name.LocalName == "tbody" &&
                    rows[0].Elements().All(cell => cell.Name.LocalName == "td") &&
                    rows[0].Elements().Select(cell => cell.Value).SequenceEqual(new[] { "Alpha", "" }) &&
                    rows[0].Elements().Select(cell => (string?)cell.Attribute("align")).SequenceEqual(new[] { "left", "left" }) &&
                    SelectedExact(),
                    "actual HTML contains one exact data row and two left-aligned td cells, no invented header or other content");
                Console.WriteLine("Native row trailing blank accepted: actual full data-row selection copies exact two-cell Markdown and HTML, including the explicit empty Note and no header.");

                bool OwnsLiteral() => surface.SourceText == text && surface.IsEffectivelyVisible &&
                    grid.IsAttachedToVisualTree() && surface.IsVisualAncestorOf(grid) &&
                    ReferenceEquals(TopLevel.GetTopLevel(grid), window) &&
                    grid.RowDefinitions.Count == 2 && grid.ColumnDefinitions.Count == 2 &&
                    Cells().Zip(borders).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                    Cells().Length == borders.Length && borders.Select((b, i) =>
                        ReferenceEquals(b.GetVisualParent(), grid) && ReferenceEquals(b.Child, cells[i]) &&
                        ReferenceEquals(cells[i].SelectionOwner, surface) &&
                        Grid.GetRow(b) == i / 2 && Grid.GetColumn(b) == i % 2 &&
                        cells[i].RichTableCell is { } position && ReferenceEquals(position.Grid, grid) &&
                        position.Row == i / 2 && position.Column == i % 2).All(value => value) &&
                    cells.Take(3).Select(b => b.Text ?? b.Inlines?.Text)
                        .SequenceEqual(new[] { "Item", "Note", "Alpha" }) &&
                    string.IsNullOrEmpty(blank.Text ?? blank.Inlines?.Text);

                bool SelectedExact() => OwnsLiteral() && alpha.IsFocused && surface.HasBlockSelection &&
                    surface.CanCopyBlockSelection && alpha.SelectedText == selectedText &&
                    Math.Min(alpha.SelectionStart, alpha.SelectionEnd) == offset &&
                    Math.Max(alpha.SelectionStart, alpha.SelectionEnd) == alpha.TextLength &&
                    cells.Take(2).All(block => string.IsNullOrEmpty(block.SelectedText) && block.SelectionStart == block.SelectionEnd) &&
                    string.IsNullOrEmpty(blank.SelectedText) && blank.SelectionStart == 0 && blank.SelectionEnd == 0;

                Point Position(FindTextBlock block, int at)
                {
                    var caret = block.TextLayout.HitTestTextPosition(at);
                    var owned = block.GetVisualParent();
                    var y = Math.Clamp(block.Padding.Top + caret.Center.Y, 0.5, block.Bounds.Height - 0.5);
                    for (var x = 0.5; x < block.Bounds.Width; x += 0.5)
                    {
                        var local = new Point(x, y);
                        if (block.TextLayout.HitTestPoint(local - new Point(block.Padding.Left, block.Padding.Top)).TextPosition == at &&
                            block.TranslatePoint(local, window) is { } point &&
                            window.InputHitTest(point) is Visual hit &&
                            (ReferenceEquals(hit, block) || ReferenceEquals(hit, owned)))
                            return point;
                    }
                    throw new InvalidOperationException("No exact physical Alpha caret hit.");
                }

                Point BlankHit(Border border, FindTextBlock block)
                {
                    // Prefer the empty block's own geometric center, still
                    // proving actual platform hit identity. A blank may have
                    // no glyph hit extent, so its mounted border is valid.
                    if (block.Bounds.Width > 0 && block.Bounds.Height > 0 &&
                        block.TranslatePoint(new Point(block.Bounds.Width / 2, block.Bounds.Height / 2), window) is { } center &&
                        window.InputHitTest(center) is Visual centerHit &&
                        (ReferenceEquals(centerHit, block) || ReferenceEquals(centerHit, border)))
                        return center;
                    foreach (var y in new[] { border.Bounds.Height / 2, border.Bounds.Height - 0.5, 0.5 })
                    for (var x = border.Bounds.Width - 0.5; x > 0; x -= 0.5)
                        if (border.TranslatePoint(new Point(x, y), window) is { } point &&
                            window.InputHitTest(point) is Visual hit &&
                            (ReferenceEquals(hit, block) || ReferenceEquals(hit, border)))
                            return point;
                    throw new InvalidOperationException("No exact physical mounted blank cell hit; geometry preflight failed.");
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
