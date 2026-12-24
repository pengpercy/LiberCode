using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Product-quality native UI: frozen LargeTextViewer.tsx:398-406 and
    // VirtualTablePreview.tsx:138-164 support table selection/copy. Only
    // one already selected native cached cell, not copy-all or browser parity.
    internal static void NativeDelimitedCellCopy()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "delimited-cell-copy", csvName = "alpha.csv", tsvName = "beta.tsv", textName = "notes.txt";
        const string csvValue = "quote \"yes\"\nsecond line", tsvValue = "embedded\ttab", sentinel = "prior synthetic clipboard";
        const string copyName = "InspectorDelimitedCopyCell";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var csv = Path.Combine(checkout.FullName, csvName);
        var tsv = Path.Combine(checkout.FullName, tsvName);
        var text = Path.Combine(checkout.FullName, textName);
        File.WriteAllBytes(csv, Encoding.UTF8.GetBytes("Name,Detail,Count\n\"Alpha, Beta\",\"quote \"\"yes\"\"\nsecond line\",7\nGamma,ordinary,9\n"));
        File.WriteAllBytes(tsv, Encoding.UTF8.GetBytes("Item\tDescription\tQuantity\nWidget\t\"embedded\ttab\"\t11\nGadget\tplain\t12\n"));
        File.WriteAllText(text, "ordinary peer note\n");
        var original = new[] { csv, tsv, text }.ToDictionary(path => path, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Delimited cell copy", Selection);
        store.WriteComposerDraft(thread.ThreadId, "Keep original unsent text.");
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
            var selectedValue = panel.FindControl<TextBlock>("InspectorDelimitedSelectedCellValue")!;
            var toggle = panel.FindControl<Button>("InspectorDelimitedGridToggle")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            Write(sentinel);
            Require(Read() == sentinel, "actual native headless clipboard owns its synthetic initial text");

            OpenGrid(csvName, csv);
            SelectB2(csvValue);
            var firstSheet = grid.Sheet;
            var csvCopy = CopyButton() is not null;
            Back(); OpenGrid(tsvName, tsv);
            SelectB2(tsvValue);
            Require(!ReferenceEquals(grid.Sheet, firstSheet), "the actual TSV grid owns a distinct cached sheet");
            var tsvCopy = CopyButton() is not null;
            Back(); OpenGrid(csvName, csv);
            SelectB2(csvValue);
            Require(Read() == sentinel && Unchanged(), "selection alone changes no clipboard, source, draft, queue or turn");
            Console.WriteLine("native delimited cell copy preflight: exact current physical CSV multiline and TSV embedded-tab cells, distinct cached sheets, clipboard sentinel and source/draft unchanged");
            if (!csvCopy && !tsvCopy && CopyButton() is null)
                throw new InvalidOperationException("native delimited cell copy red: selected cached CSV and TSV cells lack a native copy action");
            Require(csvCopy && tsvCopy && CopyButton() is { IsEffectivelyEnabled: true },
                "both exact selected single-cell native table surfaces expose usable Copy");

            var copy = CopyButton()!;
            Press(copy, "physical native CSV selected-cell Copy");
            WaitFor(() => Read() == csvValue, "native clipboard receives the exact cached CSV multiline cell alone");
            Require(grid.SelectedAddress == "B2" && grid.SelectedValue == csvValue && Unchanged(),
                "copy preserves exact selection and local source ownership");

            // Header-mode delimited tables intentionally allow only single-cell
            // navigation; preserve that existing contract rather than inventing
            // range selection or copy-all in this single-cell product increment.
            Write(sentinel);
            Require(grid.Focus(), "actual current grid holds keyboard focus");
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            window.KeyRelease(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
            Pump(80);
            Require(grid.SelectedAddress == "B2" && grid.SelectedValue == csvValue && grid.CanCopyCell &&
                Read() == sentinel, "physical Shift+Right does not create a range or write the clipboard");

            Back(); OpenGrid(tsvName, tsv);
            SelectB2(tsvValue);
            Write(sentinel);
            copy = CopyButton() ?? throw new InvalidOperationException("Missing native TSV copy action.");
            Press(copy, "physical native TSV selected-cell Copy");
            WaitFor(() => Read() == tsvValue, "actual clipboard receives exactly the TSV cell including embedded tab");
            Require(grid.SelectedAddress == "B2" && grid.SelectedValue == tsvValue && Unchanged(),
                "copy preserves current exact TSV selection and source");

            // A retained XAML control can receive a late routed event after its
            // surface closes. Simulate only that stale boundary, not the
            // positive copy action above, which was physically clicked.
            var retired = copy;
            Write(sentinel);
            Back(); Open(textName, text);
            WaitFor(() => vm.InspectorFileLines.Any(line => line.Text == "ordinary peer note") &&
                !grid.IsEffectivelyVisible && !retired.IsEffectivelyVisible && grid.Sheet is null,
                "actual peer text retires cached table, source grid and action");
            retired.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(80);
            Require(Read() == sentinel && Unchanged(), "stale retired Copy event cannot write clipboard or mutate files/session");
            Console.WriteLine("native delimited cell copy accepted: exact physically copied CSV newline and TSV tab, no range/all copy and retired control refused, original files/draft/queue/turn unchanged");

            void Open(string name, string path)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local Files row mounts exact peer " + name);
                Press(row!, "physical file row " + name);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible,
                    "actual current file matches expected local path");
            }
            void OpenGrid(string name, string path)
            {
                Open(name, path);
                WaitFor(() => vm.HasInspectorDelimitedGrid && toggle.IsEffectivelyVisible && !vm.IsInspectorDelimitedGridVisible,
                    "default native delimited text offers its current read-only table");
                Press(toggle, "physical delimited table toggle");
                WaitFor(() => grid.IsEffectivelyVisible && grid.Sheet is not null &&
                    ReferenceEquals(grid.Sheet, vm.InspectorDelimitedGridSheet) && selectedValue.IsEffectivelyVisible,
                    "exact currently mounted grid owns its current cached sheet");
            }
            void SelectB2(string expected)
            {
                Button? cell = null;
                WaitFor(() => (cell = grid.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "B2")) is not null,
                    "actual mounted B2 data cell");
                Press(cell!, "physical B2 table selection");
                WaitFor(() => grid.SelectedAddress == "B2" && grid.SelectedValue == expected &&
                    selectedValue.Text == expected && grid.CanCopyCell && grid.OwnsSelection(vm.InspectorDelimitedGridSheet),
                    "the exact cached cell value retains its original separator");
            }
            void Back()
            {
                Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)), "physical Files back");
                WaitFor(() => !vm.IsFileViewerVisible, "current file viewer retires");
            }
            Button? CopyButton() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.Name == copyName && b.IsEffectivelyVisible && b.IsAttachedToVisualTree() &&
                b.Bounds.Width > 0 && b.Bounds.Height > 0);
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
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } target &&
                                window.InputHitTest(target) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                            {
                                point = target;
                                return true;
                            }
                    return false;
                }, reason);
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left); Pump(100);
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string value) => clipboard.SetTextAsync(value).GetAwaiter().GetResult();
            bool Unchanged() => original.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == "Keep original unsent text." && observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
