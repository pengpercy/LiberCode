using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDelimitedReadOnlyGrid()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-delimited-readonly-grid-fixture";
        var fixture = Directory.CreateTempSubdirectory("libercode-delimited-readonly-grid-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        var uiText = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldLanguage = (string)language.GetValue(null)!;
        var setLanguage = uiText.GetMethod("SetLanguage")!;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var csv = Path.Combine(root, "report.csv");
            var tsv = Path.Combine(root, "inventory.tsv");
            var note = Path.Combine(root, "note.txt");
            var csvBytes = Encoding.UTF8.GetBytes("Name,Detail,Count\n\"Alpha, Beta\",\"quote \"\"yes\"\"\nsecond line\",7\nGamma,ordinary,9\n");
            var tsvBytes = Encoding.UTF8.GetBytes("Item\tDescription\tQuantity\nWidget\t\"embedded\ttab\"\t11\nGadget\tplain\t12\n");
            File.WriteAllBytes(csv, csvBytes);
            File.WriteAllBytes(tsv, tsvBytes);
            File.WriteAllText(note, "Unrelated ordinary note\n");
            store.WriteSetting("language", "English");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + projectId, root);
            var thread = store.CreateThread(projectId, "Fixture", "Delimited read-only grid", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "local synthetic delimited fixture disables background updates");
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = thread };
            setLanguage.Invoke(null, ["English"]);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs();
            var csvChip = Chip(csv);
            var tsvChip = Chip(tsv);
            var noteChip = Chip(note);
            var links = new StackPanel { Children = { csvChip, tsvChip, noteChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = workspace };
            window.Show();
            window.Activate();
            Pump(150);

            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            var summary = inspector.FindControl<TextBlock>("InspectorDelimitedStatus")!;
            Button? Toggle() => inspector.FindControl<Button>("InspectorDelimitedGridToggle");
            Control? Table() => inspector.FindControl<Control>("InspectorDelimitedGrid");
            TextBlock? Value() => inspector.FindControl<TextBlock>("InspectorDelimitedSelectedCellValue");

            OpenText(csvChip, csv, csvBytes.Length, "Name\tDetail\tCount", "Alpha, Beta\tquote \"yes\" ↵ second line\t7",
                "Gamma\tordinary\t9");
            var csvGridOffered = Toggle() is { IsEffectivelyVisible: true };
            OpenText(tsvChip, tsv, tsvBytes.Length, "Item\tDescription\tQuantity", "Widget\tembedded tab\t11", "Gadget\tplain\t12");
            var tsvGridOffered = Toggle() is { IsEffectivelyVisible: true };
            OpenText(csvChip, csv, csvBytes.Length, "Name\tDetail\tCount", "Alpha, Beta\tquote \"yes\" ↵ second line\t7",
                "Gamma\tordinary\t9");
            Require(File.ReadAllBytes(csv).SequenceEqual(csvBytes) && File.ReadAllBytes(tsv).SequenceEqual(tsvBytes) &&
                !workspace.CanStartInspectorTextEdit && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "physical CSV and TSV text preview leaves owned sources and conversation unchanged");
            Console.WriteLine("native delimited grid preflight: actual CSV and TSV headers, quoted values and dimensions observed in current text; source bytes unchanged");
            if (!csvGridOffered && !tsvGridOffered && Toggle() is not { IsEffectivelyVisible: true })
                Console.WriteLine("native delimited grid old outcome: both ordinary files are flattened into text and no native grid toggle is visible");
            Require(csvGridOffered && tsvGridOffered && Toggle() is { IsEffectivelyVisible: true },
                "native delimited grid red: complete ordinary delimited files must offer a real read-only table");
            Press(Toggle()!, "physical CSV table toggle");
            WaitFor(() => Table() is { IsEffectivelyVisible: true } && !fileLines.IsEffectivelyVisible &&
                GridHasHeader("Name", "Detail", "Count"), "actual native CSV table has distinct column headers");
            Press(Cell("A2"), "physical quoted comma cell");
            WaitFor(() => Value()?.Text == "Alpha, Beta", "quoted delimiter stays in one selected table cell");
            Press(Cell("B2"), "physical quoted multiline cell");
            WaitFor(() => Value()?.Text == "quote \"yes\"\nsecond line", "escaped quotes and original multiline selected value remain exact");
            Press(Cell("C3"), "physical numeric cell");
            WaitFor(() => Value()?.Text == "9", "CSV numeric cached value belongs to the actual third row");

            Press(Toggle()!, "physical return to CSV text projection");
            WaitFor(() => fileLines.IsEffectivelyVisible && Table() is not { IsEffectivelyVisible: true },
                "explicit text mode restores original projection");
            OpenText(tsvChip, tsv, tsvBytes.Length, "Item\tDescription\tQuantity", "Widget\tembedded tab\t11", "Gadget\tplain\t12");
            Require(Toggle() is { IsEffectivelyVisible: true }, "TSV also has a table toggle");
            Press(Toggle()!, "physical TSV table toggle");
            WaitFor(() => Table() is { IsEffectivelyVisible: true } && GridHasHeader("Item", "Description", "Quantity"),
                "actual TSV table has its own headers, no stale CSV presentation");
            Press(Cell("B2"), "physical literal tab cell");
            WaitFor(() => Value()?.Text == "embedded\ttab", "literal tab inside TSV cell is not flattened in table selection");
            Press((Button)noteChip.Content!, "physical switch to unrelated ordinary text");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == note &&
                workspace.InspectorFileText.Contains("Unrelated ordinary note", StringComparison.Ordinal) &&
                fileLines.IsEffectivelyVisible && Toggle() is not { IsEffectivelyVisible: true } &&
                Table() is not { IsEffectivelyVisible: true }, "leaving delimited owner clears table and selection");
            OpenText(csvChip, csv, csvBytes.Length, "Name\tDetail\tCount", "Alpha, Beta\tquote \"yes\" ↵ second line\t7",
                "Gamma\tordinary\t9");
            Require(Table() is not { IsEffectivelyVisible: true } && Toggle() is { IsEffectivelyVisible: true } &&
                File.ReadAllBytes(csv).SequenceEqual(csvBytes) && File.ReadAllBytes(tsv).SequenceEqual(tsvBytes) &&
                File.ReadAllText(note) == "Unrelated ordinary note\n" &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "reopening uses its own text and preserves all local source bytes");
            Console.WriteLine("native delimited grid accepted: physical CSV/TSV table headers and exact cached cells, explicit text and owner reset, source bytes unchanged");

            void OpenText(InlineFileChip chip, string path, int bytes, params string[] expected)
            {
                Press((Button)chip.Content!, "physical scoped delimited file chip");
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == path && fileLines.IsEffectivelyVisible &&
                    summary.IsEffectivelyVisible && summary.Text == $"2 rows · 3 columns · {bytes} B" &&
                    expected.All(text => workspace.InspectorFileText.Contains(text, StringComparison.Ordinal)),
                    "actual native delimited text and precise mounted size status match source");
            }

            bool GridHasHeader(params string[] headers) => Table() is { } table &&
                headers.All(header => table.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.IsEffectivelyVisible && text.Text == header));

            Button Cell(string address)
            {
                Button? found = null;
                WaitFor(() => Table() is { } table && (found = table.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == address))
                    is not null, $"actual native delimited grid cell {address}");
                return found!;
            }

            void Press(Button button, string reason)
            {
                Point? hit = null;
                button.BringIntoView();
                WaitFor(() =>
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window!) is { } point &&
                                window!.InputHitTest(point) is Visual visual &&
                                (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                            {
                                hit = point;
                                return true;
                            }
                    return false;
                }, reason);
                window!.MouseMove(hit!.Value); window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            setLanguage.Invoke(null, [oldLanguage]);
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
    }
}
