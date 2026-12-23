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
    internal static void NativeDelimitedGridLimits()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-delimited-grid-limits-fixture";
        var fixture = Directory.CreateTempSubdirectory("libercode-delimited-grid-limits-");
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
            var tsv = Path.Combine(root, "partial.tsv");
            var note = Path.Combine(root, "note.txt");
            var csvBytes = Encoding.UTF8.GetBytes("Name,Detail,Count\n\"Alpha, Beta\",\"quote \"\"yes\"\"\nsecond line\",7\nGamma,ordinary,9\n");
            var tsvBytes = Encoding.UTF8.GetBytes("Item\tQuantity\n" + string.Concat(Enumerable.Repeat("Widget\t11\n", 100)));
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

            Press((Button)csvChip.Content!, "physical open complete CSV");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == csv && fileLines.IsEffectivelyVisible &&
                Toggle() is { IsEffectivelyVisible: true }, "complete ordinary CSV offers the table in text mode");
            Press(Toggle()!, "physical complete table toggle");
            WaitFor(() => Table() is { IsEffectivelyVisible: true } && GridHasHeader("Name", "Detail", "Count"),
                "the actual table admits header only as a header");
            Require(!Table()!.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetName(button) == "A1"), "the header is not a selectable data cell");
            Press(Cell("A2"), "physical first data cell");
            WaitFor(() => Value()?.Text == "Alpha, Beta", "first data cell selected");
            workspace.IsRightPanelOpen = false;
            Pump(120);
            workspace.IsRightPanelOpen = true;
            WaitFor(() => fileLines.IsEffectivelyVisible && Toggle() is { IsEffectivelyVisible: true } &&
                Table() is not { IsEffectivelyVisible: true }, "hiding and remounting inspector resets grid mode");
            Press(Toggle()!, "physical reopen table after remount");
            WaitFor(() => Table() is { IsEffectivelyVisible: true } && Value()?.Text == "Alpha, Beta",
                "fresh table selection is first data cell");

            Press((Button)tsvChip.Content!, "physical open genuinely truncated TSV");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == tsv && fileLines.IsEffectivelyVisible &&
                summary.IsEffectivelyVisible && summary.Text?.EndsWith(" (partial)", StringComparison.Ordinal) == true &&
                workspace.InspectorFileText.Contains("Widget\t11", StringComparison.Ordinal) &&
                Toggle() is not { IsEffectivelyVisible: true } &&
                Table() is not { IsEffectivelyVisible: true }, "partial TSV displays original bounded text and no table");
            Press((Button)noteChip.Content!, "physical open distinct text");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == note &&
                workspace.InspectorFileText.Contains("Unrelated ordinary note", StringComparison.Ordinal) &&
                Table() is not { IsEffectivelyVisible: true } && Toggle() is not { IsEffectivelyVisible: true },
                "ordinary text owner carries no delimited grid");
            Require(File.ReadAllBytes(csv).SequenceEqual(csvBytes) && File.ReadAllBytes(tsv).SequenceEqual(tsvBytes) &&
                File.ReadAllText(note) == "Unrelated ordinary note\n" && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "limits, mount changes and viewing preserve source bytes and transcript");
            Console.WriteLine("native delimited grid limits accepted: nonselectable header, mount reset and genuine truncation fallback; source bytes unchanged");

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
