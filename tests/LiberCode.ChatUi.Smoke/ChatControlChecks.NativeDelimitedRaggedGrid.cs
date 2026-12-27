using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDelimitedRaggedGrid()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-delimited-ragged", draft = "Keep untouched local unsent draft.";
        const string sentinel = "synthetic clipboard sentinel";
        // Frozen largeText.worker.test.ts:60, one contiguous local fixture,
        // not a network worker or chunked request.
        const string frozen = "\uFEFF\r\n\r\nName, full;Role\r\nDoe, Jane;Engineer\r\n\r\nPri\"nce;\"Writer\r\nand \"\"artist\"\"\"\r\n\"\"";
        const string multiline = "Writer\r\nand \"artist\"";
        string[][] expected = [["Name, full", "Role"], ["Doe, Jane", "Engineer"], [""],
            ["Pri\"nce", multiline], [""]];
        var bytes = Encoding.UTF8.GetBytes(frozen);
        var parsed = DelimitedPreviewReader.Parse(PreviewTextDecoder.Decode(bytes).Text!, ',');
        Require(!parsed.Truncated && parsed.Delimiter == ';' && ExactRows(parsed.Rows, expected),
            "exact frozen five ragged parsed records including leading blank removal, explicit empty rows and quoted original CRLF");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var csv = Path.Combine(checkout.FullName, "people.csv");
        var shortTsv = Path.Combine(checkout.FullName, "short.tsv");
        var extra = Path.Combine(checkout.FullName, "extra.csv");
        var truncated = Path.Combine(checkout.FullName, "truncated.csv");
        File.WriteAllBytes(csv, bytes);
        File.WriteAllText(shortTsv, "Name\tValue\nOnly name\nComplete\t7\n");
        File.WriteAllText(extra, "Name,Value\nItem,7,extra\n");
        File.WriteAllText(truncated, "Name,Value\n" + string.Concat(Enumerable.Repeat("Item,7\n", 100)));
        var original = new[] { csv, shortTsv, extra, truncated }.ToDictionary(path => path, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Ragged CSV", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var panel = new RightPanelTabs { Width = 760, DataContext = vm };
        var window = new Window { Width = 950, Height = 820, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            var clipboard = window.Clipboard!;
            var grid = panel.FindControl<InspectorXlsxGrid>("InspectorDelimitedGrid")!;
            var value = panel.FindControl<TextBlock>("InspectorDelimitedSelectedCellValue")!;
            var toggle = panel.FindControl<Button>("InspectorDelimitedGridToggle")!;
            var copy = panel.FindControl<Button>("InspectorDelimitedCopyCell")!;
            var summary = panel.FindControl<TextBlock>("InspectorDelimitedStatus")!;
            var text = panel.FindControl<ItemsControl>("FileLines")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            Write(sentinel);
            Open(csv);
            WaitFor(() => text.IsEffectivelyVisible && summary.IsEffectivelyVisible &&
                vm.InspectorFileText.Contains("Name, full\tRole", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Doe, Jane\tEngineer", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Pri\"nce\tWriter ↵ and \"artist\"", StringComparison.Ordinal),
                "actual frozen complete CSV text fallback has decoded original rows");
            Require(Read() == sentinel && Durable() && !vm.IsInspectorDelimitedGridVisible,
                "actual local source and independent draft are unchanged before any table or copy action");
            Console.WriteLine("Native ragged delimited preflight: exact frozen parsed five records and actual mounted complete semicolon CSV text, untouched source and draft.");
            Require(toggle.IsEffectivelyVisible && vm.HasInspectorDelimitedGrid,
                "native ragged delimited red: complete header-bounded CSV records with empty or omitted trailing fields must offer the existing read-only table");

            var pureGrid = parsed.CreateReadOnlyGrid();
            Require(pureGrid is not null && ReferenceEquals(pureGrid.Rows, parsed.Rows) &&
                ExactRows(pureGrid.Rows, expected) && pureGrid.Navigation is { RowCount: 5, ColumnCount: 2 },
                "grid projection uses the exact same original ragged row instances and header extent");
            ShowGrid();
            Require(grid.Sheet is { } mounted && ExactRows(mounted.Rows, expected) &&
                mounted.Navigation is { RowCount: 5, ColumnCount: 2 } &&
                grid.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "Name, full") &&
                grid.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "Role"),
                "actual mounted table keeps exact five original records, two source header columns, not padded rows");
            Select("B4", multiline, copyable: true);
            Press(copy, "physical real present multiline cached cell copy");
            WaitFor(() => Read() == multiline, "actual headless clipboard preserves original CRLF and quoted contents");
            Require(Durable(), "present cell copy preserves original files and draft");
            Write(sentinel);
            Select("A3", "", copyable: true);
            Require(Read() == sentinel, "explicit source empty field remains a valid selected cell without automatic copying");
            Press(copy, "physical explicitly present empty source cell Copy");
            WaitFor(() => string.IsNullOrEmpty(Read()), "actual native clipboard clears on explicit present empty-cell Copy");
            Require(grid.SelectedAddress == "A3" && grid.CanCopyCell && Durable(),
                "copying the explicitly present empty source value changes no source or selection");
            Write(sentinel);
            Require(Read() == sentinel, "restored clipboard sentinel before selecting a missing source field");
            Console.WriteLine("Native ragged delimited empty vector: explicit present empty A3 physical Copy clears clipboard; restored sentinel precedes missing B3 refusal.");
            var reentered = 0;
            var staleEnabled = false;
            EventHandler<AvaloniaPropertyChangedEventArgs> onSelection = (_, args) =>
            {
                if (args.Property != InspectorXlsxGrid.SelectedAddressProperty || grid.SelectedAddress != "B3") return;
                reentered++;
                staleEnabled = copy.IsEffectivelyEnabled && grid.CanCopyCell;
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            grid.PropertyChanged += onSelection;
            try { Select("B3", "", copyable: false); }
            finally { grid.PropertyChanged -= onSelection; }
            Require(reentered == 1 && staleEnabled && Read() == sentinel,
                "synchronous address publication still exposes old enabled Copy but missing source coordinate cannot authorize clipboard");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            Require(Read() == sentinel && Durable(), "visual missing tail is not a cached source field and late routed Copy cannot clear clipboard");
            Select("B5", "", copyable: false);
            Require(Read() == sentinel && Durable(), "terminal blank record remains visible without fictitious missing-cell authority");
            Console.WriteLine("Native ragged delimited vector: frozen rows unchanged, exact physical multiline Copy, explicit blank distinct from visual missing tail, sentinel stable.");

            Back(); Open(shortTsv);
            ShowGrid();
            Require(grid.Sheet is { } shortSheet && ExactRows(shortSheet.Rows, [["Name", "Value"], ["Only name"], ["Complete", "7"]]),
                "ordinary short nonempty record also preserves original trailing-field absence");
            Select("B2", "", copyable: false);
            Require(Read() == sentinel && Durable(), "short ordinary row's missing field is not an available source copy");
            Select("B3", "7", copyable: true);
            Press(copy, "physical actual next complete TSV field Copy");
            WaitFor(() => Read() == "7", "subsequent actual source cell copy remains usable");
            Write(sentinel);
            Back(); Open(extra);
            WaitFor(() => text.IsEffectivelyVisible && vm.InspectorFileText.Contains("Item\t7\textra", StringComparison.Ordinal) &&
                summary.IsEffectivelyVisible, "actual above-header extra field remains visible in bounded fallback text");
            Require(!vm.HasInspectorDelimitedGrid && !toggle.IsEffectivelyVisible && grid.Sheet is null,
                "extra source field beyond header still rejects grid, not hidden or truncated into it");
            Back(); Open(truncated);
            WaitFor(() => text.IsEffectivelyVisible && summary.IsEffectivelyVisible &&
                vm.InspectorFileText.Contains("Item\t7", StringComparison.Ordinal) &&
                (summary.Text?.EndsWith(" (partial)", StringComparison.Ordinal) == true ||
                 summary.Text?.EndsWith("（部分）", StringComparison.Ordinal) == true),
                "actual truncated report keeps bounded fallback text and partial status");
            Require(!vm.HasInspectorDelimitedGrid && !toggle.IsEffectivelyVisible && grid.Sheet is null &&
                Read() == sentinel && Durable(), "truncated grid remains refused, original source/clipboard/draft unchanged");
            Console.WriteLine("Native ragged delimited accepted: complete bounded short records keep table, missing fields never copy, real fields copy exactly, extra fields and truncation remain refused.");

            void Open(string path)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.FullPath == path)) is not null,
                    "actual registered local Files row owns exact peer");
                Press(row!, "physical local Files row");
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible,
                    "actual local file viewer owns exact path");
            }
            void ShowGrid()
            {
                WaitFor(() => vm.HasInspectorDelimitedGrid && toggle.IsEffectivelyVisible && !vm.IsInspectorDelimitedGridVisible,
                    "complete local ragged table toggle is mounted");
                Press(toggle, "physical table toggle");
                WaitFor(() => grid.IsEffectivelyVisible && grid.Sheet is not null &&
                    ReferenceEquals(grid.Sheet, vm.InspectorDelimitedGridSheet) && !text.IsEffectivelyVisible,
                    "current mounted read-only table owns the exact cached sheet");
            }
            void Select(string address, string expectedValue, bool copyable)
            {
                Button? cell = null;
                WaitFor(() => (cell = grid.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetName(button) == address)) is not null,
                    "actual visible cached grid cell " + address);
                Press(cell!, "physical current table cell selection " + address);
                WaitFor(() => grid.SelectedAddress == address && grid.SelectedValue == expectedValue &&
                    (value.Text ?? "") == expectedValue && grid.CanCopyCell == copyable && copy.IsEffectivelyEnabled == copyable,
                    "exact selected row coordinate, value and source-only Copy authority");
            }
            void Back()
            {
                Press(panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand)), "physical Files Back");
                WaitFor(() => !vm.IsFileViewerVisible && grid.Sheet is null, "old cached table retired");
            }
            void Press(Button button, string reason)
            {
                Point? point = null;
                button.BringIntoView();
                WaitFor(() =>
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } at &&
                                window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                            { point = at; return true; }
                    return false;
                }, reason);
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left); Pump(100);
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string data) => clipboard.SetTextAsync(data).GetAwaiter().GetResult();
            bool Durable() => original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static bool ExactRows(IReadOnlyList<IReadOnlyList<string>> rows, string[][] expected) =>
            rows.Count == expected.Length && rows.Zip(expected).All(pair => pair.First.SequenceEqual(pair.Second));
    }
}
