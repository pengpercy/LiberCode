using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLargeMarkdownTableSection()
    {
        // Independent native large-Markdown preview regression: a short
        // complete table fits one 32-line section, but not the prior section's
        // remainder. Never alter the Markdown source to repair rendering.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string tail = "TableRow16";
        const string head = "TableHeader";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(root.FullName, "large-table.md");
        var peer = Path.Combine(root.FullName, "peer.txt");
        var prefix = string.Concat(Enumerable.Range(1, 14).Select(i => $"Prior prose {i:D2}\n")) + "\n";
        var table = "| TableHeader | Note |\n| --- | --- |\n" +
            string.Concat(Enumerable.Range(1, 16).Select(i => $"| TableRow{i:D2} | data{i:D2} |\n"));
        // Exact ordinary bounded table: 18 lines, no fence or active content.
        // The long independent tail forces a genuinely read-only full preview.
        var filler = new string('x', 4120) + "\n\n";
        var original = prefix + table + "\n" + string.Concat(Enumerable.Repeat(filler, 270));
        File.WriteAllText(path, original);
        File.WriteAllText(peer, "unrelated peer");
        var bytes = File.ReadAllBytes(path);
        var peerBytes = File.ReadAllBytes(peer);
        Require(bytes.Length > 1024 * 1024 && bytes.Length <= ReadOnlyMarkdownPreview.MaximumBytes &&
            table.Count(c => c == '\n') == 18 && table.Length < 4096,
            "actual source exceeds initial sampled preview but complete authored table fits one bounded section");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:large-table-fixture", root.FullName);
        var thread = store.CreateThread("large-table-fixture", "Fixture", "Large Markdown table", Selection);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert Markdown fixture disables background updates");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs();
        var chip = new InlineFileChip { File = new("large-table.md", path, null, "", "DOC") };
        var peerChip = new InlineFileChip { File = new("peer.txt", peer, null, "", "TXT") };
        var links = new StackPanel { Children = { chip, peerChip } };
        var layout = new Grid { ColumnDefinitions = new("180,*"), Children = { links, panel } };
        Grid.SetColumn(panel, 1);
        var window = new Window { Width = 1300, Height = 1000, Content = layout, DataContext = vm };
        window.Show(); window.Activate(); Pump(160);
        try
        {
            Press((Button)chip.Content!, "physical large Markdown chip");
            var eye = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
            var rows = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && eye.IsEffectivelyVisible && !vm.CanStartInspectorTextEdit,
                "actual large local source offers the read-only Markdown preview");
            Press(eye, "physical render-preview toggle");
            WaitFor(() => rows.ItemsSource is IReadOnlyList<ReadOnlyMarkdownPreview> && rows.ItemsPanelRoot is VirtualizingStackPanel &&
                rows.ItemCount > 100 && viewport.IsEffectivelyVisible, "actual inert virtualized full Markdown is mounted");
            var sections = (IReadOnlyList<ReadOnlyMarkdownPreview>)rows.ItemsSource!;
            Require(string.Concat(sections.Select(section => section.Source)) == original &&
                sections.All(section => section.Source.Length is > 0 and <= 4096) && !vm.IsInspectorTextEditing && Immutable(),
                "full scope preserves every byte, bounded section sizes, original file and no execution");
            var headerSection = Enumerable.Range(0, sections.Count).Single(i => sections[i].Source.Contains(head, StringComparison.Ordinal));
            var lastSection = Enumerable.Range(0, sections.Count).Single(i => sections[i].Source.Contains(tail, StringComparison.Ordinal));
            WaitFor(() => FindExact(head) is not null && FindExact("TableRow01") is not null &&
                rows.ContainerFromIndex(headerSection) is { IsArrangeValid: true }, "actual header and first row are rendered in native table controls");
            // The last line is near the start; scrolling just enough realizes
            // its virtual section if the native viewport is shorter.
            if (rows.ContainerFromIndex(lastSection) is null) rows.ScrollIntoView(lastSection);
            WaitFor(() => rows.ContainerFromIndex(lastSection) is { IsArrangeValid: true } &&
                FindContaining(tail) is not null, "actual final authored row is realized");
            var header = FindExact(head);
            var first = FindExact("TableRow01");
            var last = FindExact(tail);
            var headerGrid = TableGrid(header);
            Require(headerGrid is not null && ReferenceEquals(headerGrid, TableGrid(first)) &&
                headerGrid.ColumnDefinitions.Count == 2 && headerGrid.RowDefinitions.Count >= 2 &&
                FindContaining(tail) is not null && Immutable(),
                "real first row uses the native table and the final authored row is present somewhere");
            Console.WriteLine("native large Markdown table preflight: real virtual preview retains exact source; header and first row share native table, final row realized");
            if (headerSection != lastSection && !ReferenceEquals(headerGrid, TableGrid(last)))
                Console.WriteLine("native large Markdown table old outcome: one bounded authored table split across sections, final row outside its native grid");
            Require(headerSection == lastSection && sections[headerSection].Source.Contains(table, StringComparison.Ordinal) &&
                headerGrid.RowDefinitions.Count == 17 && ReferenceEquals(headerGrid, TableGrid(last)),
                "native large Markdown table red: complete bounded authored table must stay in one rendered grid through its final data row");
            Require(Immutable() && string.Concat(sections.Select(section => section.Source)) == original,
                "rendering does not rewrite source or alter the owned document");
            Press((Button)peerChip.Content!, "physical switch to sibling source");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && vm.InspectorFileText.Contains("unrelated peer", StringComparison.Ordinal) &&
                rows.ItemsSource is null && !viewport.IsEffectivelyVisible, "sibling file retires the entire previous virtual preview");
            Require(Immutable(), "no writes or conversation turns across the file switch");
            Console.WriteLine("native large Markdown table accepted: complete bounded table in one grid, exact source retained, sibling retirement");

            string Content(FindTextBlock block) => block.Inlines is { } inlines
                ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";
            FindTextBlock? FindExact(string text) => rows.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault(
                block => block.IsEffectivelyVisible && Content(block) == text);
            FindTextBlock? FindContaining(string text) => rows.GetVisualDescendants().OfType<FindTextBlock>().FirstOrDefault(
                block => block.IsEffectivelyVisible && Content(block).Contains(text, StringComparison.Ordinal));
            static Grid? TableGrid(FindTextBlock? block) => block?.GetVisualParent() is Border border &&
                border.GetVisualParent() is Grid grid && grid.ColumnDefinitions.Count == 2 ? grid : null;
            bool Immutable() => File.ReadAllBytes(path).SequenceEqual(bytes) && File.ReadAllBytes(peer).SequenceEqual(peerBytes) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0;
            void Press(Control surface, string reason)
            {
                surface.BringIntoView();
                Point? located = null;
                WaitFor(() =>
                {
                    if (!surface.IsEffectivelyVisible || !surface.IsEffectivelyEnabled || surface.Bounds.Width <= 0 || surface.Bounds.Height <= 0)
                        return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                    {
                        if (surface.TranslatePoint(new Point(surface.Bounds.Width * x, surface.Bounds.Height * y), window) is not { } point ||
                            window.InputHitTest(point) is not Visual hit ||
                            (!ReferenceEquals(hit, surface) && !surface.IsVisualAncestorOf(hit))) continue;
                        located = point;
                        return true;
                    }
                    return false;
                }, reason);
                var at = located!.Value;
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
