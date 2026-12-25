using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen FileMarkdownPreview.tsx uses ChatMarkdown; index.css:2449+
    // fits word-wrapped cells to the lane while preserving horizontal scroll.
    // Native bounded local rendered file previews only (not CSS/DOM parity).
    internal static void NativeLocalMarkdownTableWrap(bool large)
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string project = "local-markdown-table-wrap", draft = "Untouched conversation draft.";
        const string sample = "alpha beta gamma delta epsilon zeta eta theta iota kappa";
        const string sentinel = "Original isolated clipboard";
        var mode = large ? "large" : "ordinary";
        var words = sample + " " + sample;
        var narrowTable = $"| Words | Result |\n| --- | --- |\n| {words} | done |\n";
        const string wideTable = "| W1 | W2 | W3 | W4 | W5 | W6 | W7 |\n| --- | --- | --- | --- | --- | --- | --- |\n| one | two | three | four | five | six | last-visible |\n";
        var authored = narrowTable + "\n" + wideTable + "\n";
        if (large) authored += string.Concat(Enumerable.Repeat(new string('x', 4120) + "\n\n", 270));
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(root.FullName, "table.md");
        var peer = Path.Combine(root.FullName, "peer.txt");
        File.WriteAllText(path, authored); File.WriteAllText(peer, "ordinary peer note\n");
        var bytes = File.ReadAllBytes(path); var peerBytes = File.ReadAllBytes(peer);
        Require(large ? bytes.Length > 1024 * 1024 && bytes.Length <= ReadOnlyMarkdownPreview.MaximumBytes :
            bytes.Length < 4096, "exact fixture chooses the intended ordinary or large native renderer");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Native Markdown table", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var writes = 0;
        Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
        {
            ++writes;
            return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
        };
        typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var panel = new RightPanelTabs { Width = 390, DataContext = vm };
        var window = new Window { Width = 900, Height = 820, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var eye = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var host = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var sections = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
            var virtualViewport = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native fixture clipboard.");
            Write(sentinel);
            Open("table.md", path);
            if (large)
            {
                WaitFor(() => eye.IsEffectivelyVisible && !vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing,
                    "exact large local file offers only its read-only renderer");
                if (eye.IsChecked != true) Press(eye, MouseButton.Left, "show actual large rendered preview");
                WaitFor(() => sections.IsEffectivelyVisible &&
                    sections.ItemsSource is IReadOnlyList<ReadOnlyMarkdownPreview> && sections.ItemsPanelRoot is VirtualizingStackPanel &&
                    virtualViewport.IsEffectivelyVisible && sections.ItemCount > 100, "full virtualized local Markdown renderer mounts");
                Require(sections.ItemsSource is IReadOnlyList<ReadOnlyMarkdownPreview> rows &&
                    string.Concat(rows.Select(row => row.Source)) == authored && !vm.IsInspectorTextEditing,
                    "virtual read-only source remains exact and complete");
            }
            else
            {
                WaitFor(() => vm.CanStartInspectorTextEdit && vm.InspectorFileText.Contains(words, StringComparison.Ordinal),
                    "exact small local file offers existing editor and source");
                Press(panel.FindControl<Button>("EditInspectorText")!, MouseButton.Left, "physical edit action");
                WaitFor(() => vm.IsInspectorTextEditing && editor.IsEffectivelyVisible && editor.Text == authored &&
                    eye.IsEffectivelyVisible, "actual local editor opens unchanged exact source");
                Press(eye, MouseButton.Left, "physical ordinary rendered preview");
                WaitFor(() => host.IsEffectivelyVisible && host.Child is MarkdownBody && !editor.IsEffectivelyVisible,
                    "actual ordinary rendered file preview mounts");
                Require(vm.InspectorTextDraft == authored, "ordinary editor draft remains unchanged");
            }
            var display = large ? (Control)sections : host;
            var cell = FindCell(words);
            var done = FindCell("done");
            var grid = Table(cell);
            var scroll = TableScroll(grid);
            Require(ReferenceEquals(grid, Table(done)) && grid.ColumnDefinitions.Count == 2 && grid.RowDefinitions.Count == 2 &&
                cell.TextLayout.TextLines.Count > 0 && done.TextLayout.TextLines.Count == 1 &&
                scroll.IsEffectivelyVisible && scroll.Viewport.Width is > 140 and < 390 &&
                scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto && Immutable(),
                "actual narrow lane and two-column native table preserve exact authored cells and horizontal scroll affordance");
            Console.WriteLine($"native local Markdown table wrap preflight: {mode} actual narrow mounted native two-column table, exact source and untouched draft");
            if (cell.TextWrapping == TextWrapping.NoWrap && cell.TextLayout.TextLines.Count == 1 &&
                scroll.Extent.Width > scroll.Viewport.Width + 1 && Immutable() && Read() == sentinel)
                Console.WriteLine($"native local Markdown table wrap old outcome: {mode} long ordinary words stay single line and force horizontal overflow");
            RequireFits(cell, done, grid, scroll);
            var narrowLines = cell.TextLayout.TextLines.Count;
            var narrowWidth = scroll.Viewport.Width;

            // Actual context menu copy of the laid-out table still uses the
            // original logical cells, not the extra visual line breaks.
            Press(cell, MouseButton.Right, "right click actual wrapped cell");
            MenuItem? copy = null;
            WaitFor(() => (copy = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                .SingleOrDefault(menu => menu.IsOpen)?.Items.OfType<MenuItem>()
                .SingleOrDefault(item => item.Name == "MarkdownCopyTableCsv")) is
                { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Height: > 0 }, "actual table context menu mounts existing CSV action");
            Require(Read() == sentinel, "rendering and opening context menu do not copy automatically");
            var popup = TopLevel.GetTopLevel(copy!) ?? throw new InvalidOperationException("Missing actual native table menu.");
            var point = copy!.TranslatePoint(new Point(copy.Bounds.Width / 2, copy.Bounds.Height / 2), popup)
                ?? throw new InvalidOperationException("Missing actual native copy menu hit.");
            Require(popup.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, copy) || copy.IsVisualAncestorOf(hit)),
                "actual existing CSV item owns its physical pointer target");
            popup.MouseMove(point); popup.MouseDown(point, MouseButton.Left); popup.MouseUp(point, MouseButton.Left);
            WaitFor(() => Read() == $"Words,Result\n{words},done",
                "actual table CSV uses original logical words, not visual line breaks");
            Require(Immutable(), "wrapped table clipboard does not edit the file or conversation");

            // More columns than the native minimum widths fit must still be
            // horizontally scrollable, not clipped or forced to tiny cells.
            var firstWide = FindCell("W1");
            var lastWide = FindCell("last-visible");
            var wideGrid = Table(firstWide);
            var wideScroll = TableScroll(wideGrid);
            Require(ReferenceEquals(wideGrid, Table(lastWide)) && wideGrid.ColumnDefinitions.Count == 7 &&
                wideScroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto &&
                wideScroll.Extent.Width > wideScroll.Viewport.Width + 25,
                "actual wide table preserves its necessary horizontal overflow");
            lastWide.BringIntoView();
            WaitFor(() => wideScroll.Offset.X > 0 && lastWide.TranslatePoint(default, wideScroll) is { } location &&
                location.X >= -1 && location.X + lastWide.Bounds.Width <= wideScroll.Viewport.Width + 1,
                "actual BringIntoView reaches the last column through its existing horizontal scroller, no clipping");
            Require(Immutable(), "revealing the last column does not edit source");

            panel.Width = 700;
            // Reacquire the exact mounted cell if the virtual panel remeasures
            // the section; never inspect a retired visual after resize.
            WaitFor(() => FindCellOrNull(words) is { } shown && TableScroll(Table(shown)).Viewport.Width > narrowWidth + 100 &&
                shown.TextLayout.TextLines.Count < narrowLines, "wider native Files lane reflows the authored table with fewer lines");
            var widened = FindCell(words);
            var widenedDone = FindCell("done");
            Require(widened.TextWrapping == TextWrapping.Wrap && widened.TextLayout.TextLines.Count > 0 &&
                ReferenceEquals(Table(widened), Table(widenedDone)) && Immutable(), "wider rendered file remains original exact table");
            if (!large)
            {
                Press(eye, MouseButton.Left, "return to ordinary source editor");
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == authored && vm.InspectorTextDraft == authored,
                    "source editor remains unchanged after wrapping and reflow");
                Press(panel.FindControl<Button>("CancelInspectorTextEdit")!, MouseButton.Left, "cancel unchanged source editor");
                WaitFor(() => !vm.IsInspectorTextEditing, "no draft write required");
            }
            Press(panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand)), MouseButton.Left, "actual Files Back");
            WaitFor(() => !vm.IsFileViewerVisible, "current rendered file visit retires");
            Open("peer.txt", peer);
            WaitFor(() => vm.InspectorFileLines.Any(line => line.Text == "ordinary peer note") &&
                !host.IsEffectivelyVisible && !virtualViewport.IsEffectivelyVisible,
                "actual peer no longer exposes previous table");
            Require(Immutable(), "source, peer, drafts, queue and turns remain unchanged");
            Console.WriteLine($"native local Markdown table wrap accepted: {mode} word-wrapped measured lines, exact CSV, necessary wide scroll, resize and peer retirement");

            void RequireFits(FindTextBlock left, FindTextBlock right, Grid table, ScrollViewer viewport)
            {
                var rects = left.TextLayout.HitTestTextRange(0, words.Length).ToArray();
                var lp = left.TranslatePoint(default, table)!.Value;
                var rp = right.TranslatePoint(default, table)!.Value;
                Require(left.TextWrapping == TextWrapping.Wrap && left.TextLayout.TextLines.Count > 2 &&
                    rects.Length > 2 && AuthoredGlyphsFit(left, rects) &&
                    right.TextLayout.TextLines.Count == 1 && Math.Abs(lp.Y-rp.Y) < 1 &&
                    table.Bounds.Width <= viewport.Viewport.Width + 1 && viewport.Extent.Width <= viewport.Viewport.Width + 1 &&
                    Math.Abs(viewport.Offset.X) < 1 && Read() == sentinel && Immutable(),
                    $"native local Markdown table wrap red: {mode} exact words must wrap top-aligned into visible unclipped measured lines, fit ordinary lane without horizontal scroll");
            }

            // Native HitTestTextRange over a complete soft-wrapped line includes
            // its trailing whitespace. It can extend beyond the arranged width
            // even though every painted word fits. Admit ONLY proven literal
            // ASCII trailing spaces; keep the original geometry bounds for
            // each nonblank glyph and for every word of the full source.
            bool AuthoredGlyphsFit(FindTextBlock left, Rect[] fullRects)
            {
                var layout = left.TextLayout;
                var lines = layout.TextLines;
                if (TextOf(left) != words || fullRects.Length != lines.Count) return false;
                var cursor = 0;
                var overflowOnlyWhitespace = 0;
                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    var start = line.FirstTextSourceIndex;
                    var end = start + line.Length;
                    var trailing = line.TrailingWhitespaceLength;
                    if (start != cursor || end <= start || trailing < 0) return false;
                    // Avalonia's final formatted line may include one terminal
                    // sentinel not present in the exact authored source.
                    if (end == words.Length + 1 && i == lines.Count - 1 && trailing == 0) end--;
                    if (end > words.Length || trailing >= end - start ||
                        words.AsSpan(end - trailing, trailing).ToArray().Any(character => character != ' ')) return false;
                    var visible = layout.HitTestTextRange(start, end - start - trailing).ToArray();
                    var raw = fullRects[i];
                    var whole = layout.HitTestTextRange(start, end - start).ToArray();
                    if (visible.Length != 1 || whole.Length != 1 || !Same(raw, whole[0]) ||
                        !Inside(visible[0]) || raw.X < -1 || raw.Y < -1 || raw.Bottom > left.Bounds.Height + 1 ||
                        !Near(line.Width, visible[0].Width) || !Near(line.WidthIncludingTrailingWhitespace, raw.Width)) return false;
                    if (trailing > 0)
                    {
                        var spaces = layout.HitTestTextRange(end - trailing, trailing).ToArray();
                        // Prove the only extra geometry is the actual adjacent
                        // ASCII suffix of this same line, not clipped glyphs.
                        if (spaces.Length != 1 || spaces[0].Width <= 0 ||
                            !Near(raw.X, visible[0].X) || !Near(raw.Y, visible[0].Y) ||
                            !Near(raw.Height, visible[0].Height) || !Near(spaces[0].Y, raw.Y) ||
                            !Near(spaces[0].Height, raw.Height) || !Near(spaces[0].X, visible[0].Right) ||
                            !Near(spaces[0].Right, raw.Right) ||
                            !Near(line.WidthIncludingTrailingWhitespace - line.Width, spaces[0].Width)) return false;
                        if (!Inside(raw)) overflowOnlyWhitespace++;
                    }
                    else if (!Inside(raw) || !Same(raw, visible[0])) return false;
                    cursor = end;
                }
                if (cursor != words.Length) return false;
                var wordStart = 0;
                var count = 0;
                foreach (var word in words.Split(' '))
                {
                    var glyphs = layout.HitTestTextRange(wordStart, word.Length).ToArray();
                    if (word.Length == 0 || glyphs.Length == 0 || !glyphs.All(Inside)) return false;
                    wordStart += word.Length + 1;
                    count++;
                }
                if (wordStart != words.Length + 1 || count != 20) return false;
                Console.WriteLine($"native local Markdown table glyph proof: {mode} {count} exact authored words fully inside cell, {overflowOnlyWhitespace} raw line overflow(s) proven ASCII trailing spaces only");
                return true;

                bool Inside(Rect rect) => rect.X >= -1 && rect.Right <= left.Bounds.Width + 1 &&
                    rect.Y >= -1 && rect.Bottom <= left.Bounds.Height + 1;
                static bool Near(double x, double y) => Math.Abs(x - y) < .01;
                static bool Same(Rect x, Rect y) => Near(x.X, y.X) && Near(x.Y, y.Y) &&
                    Near(x.Width, y.Width) && Near(x.Height, y.Height);
            }

            string TextOf(FindTextBlock block) => block.Inlines is { } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";
            FindTextBlock? FindCellOrNull(string value) => display.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(block => block.IsEffectivelyVisible && TextOf(block) == value && block.Bounds.Width > 0);
            FindTextBlock FindCell(string value)
            {
                FindTextBlock? found = null;
                WaitFor(() => (found = FindCellOrNull(value)) is not null, "actual table glyph row mounts " + value);
                return found!;
            }
            static Grid Table(FindTextBlock block) => block.GetVisualParent() is Border border && border.GetVisualParent() is Grid table
                ? table : throw new InvalidOperationException("Missing actual table grid.");
            static ScrollViewer TableScroll(Grid grid) => grid.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(viewport =>
                ReferenceEquals(viewport.Content, grid)) ?? throw new InvalidOperationException("Missing existing horizontal table scroll viewer.");
            void Open(string name, string file)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual current file tree row mounts " + name);
                Press(row!, MouseButton.Left, "physical local Files row " + name);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == file && vm.IsFileViewerVisible,
                    "exact selected local file owns current native viewer");
            }
            void Press(Control control, MouseButton button, string reason)
            {
                control.BringIntoView();
                Point? point = null;
                WaitFor(() =>
                {
                    if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 ||
                        control.Bounds.Height <= 0) return false;
                    foreach (var y in new[] {.5,.15,.85})
                    foreach (var x in new[] {.5,.15,.85})
                        if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is { } at &&
                            window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        { point = at; return true; }
                    return false;
                }, reason);
                window.MouseMove(point!.Value); window.MouseDown(point.Value, button);
                window.MouseUp(point.Value, button); Pump(100);
            }
            bool Immutable() => writes == 0 && File.ReadAllBytes(path).SequenceEqual(bytes) &&
                File.ReadAllBytes(peer).SequenceEqual(peerBytes) && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0;
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string text) => clipboard.SetTextAsync(text).GetAwaiter().GetResult();
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
