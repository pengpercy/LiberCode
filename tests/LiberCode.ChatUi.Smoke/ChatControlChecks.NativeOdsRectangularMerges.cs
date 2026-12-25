using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen office/sheet-cells.test.ts:72 mixed-axis B2:D3 rectangle.
    // Complete canonical local ODS cached coordinates only; no new copy authority.
    internal static async Task NativeOdsRectangularMerges()
    {
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1", "isolated native ODS fixture");
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout").FullName;
        var valid = Path.Combine(root, "rectangle.ods");
        var peer = Path.Combine(root, "missing-cover.ods");
        const string cover = "<table:covered-table-cell/>";
        const string anchor = "<table:table-cell table:number-rows-spanned=\"2\" table:number-columns-spanned=\"3\" office:value-type=\"string\"><text:p>22</text:p></table:table-cell>";
        var row1 = Row(CellText("Grid header") + CellText("12") + CellText("13") + CellText("14") + CellText("15"));
        var row2 = Row(CellText("21") + anchor + cover + cover + CellText("25"));
        var row3 = Row(CellText("31") + cover + cover + cover + CellText("35"));
        var row4 = Row(CellText("41") + CellText("42") + CellText("43") + CellText("44") + CellText("45"));
        var canonical = row1 + row2 + row3 + row4;
        Write(valid, canonical);
        Write(peer, row1 + row2 + Row(CellText("31") + cover + cover + CellText("35")) + row4);
        var candidates = new List<string> { peer };
        var invalids = new (string Name, string Rows)[]
        {
            ("missing-future-row", row1 + row2),
            ("short-covered-row", row1 + row2 + Row(CellText("31") + cover) + row4),
            ("ordinary-in-reservation", row1 + row2 + Row(CellText("31") + cover + CellText("not covered") + cover + CellText("35")) + row4),
            ("extra-orphan", canonical + Row(cover + CellText("orphan"))),
            ("overlap-future", row1 + row2 + Row(CellText("31").Replace("office:value-type", "table:number-columns-spanned=\"2\" table:number-rows-spanned=\"2\" office:value-type") + cover + cover + cover + CellText("35")) + row4),
            ("covered-nonempty", row1 + row2 + row3.Replace(cover, "<table:covered-table-cell><text:p>bad</text:p></table:covered-table-cell>") + row4),
            ("covered-attribute", row1 + row2 + row3.Replace(cover, "<table:covered-table-cell table:number-columns-repeated=\"1\"/>") + row4),
            ("repeat-before", row1.Replace("<table:table-row>", "<table:table-row table:number-rows-repeated=\"2\">") + row2 + row3 + row4),
            ("repeat-after", row1 + row2 + row3 + row4.Replace("<table:table-row>", "<table:table-row table:number-rows-repeated=\"2\">")),
            ("repeat-cell-after", canonical.Replace(CellText("45"), CellText("45").Replace("office:value-type", "table:number-columns-repeated=\"2\" office:value-type"))),
            ("hidden-row", row1 + row2 + row3.Replace("<table:table-row>", "<table:table-row table:visibility=\"collapse\">") + row4),
            ("style", canonical.Replace(anchor, anchor.Replace("office:value-type", "table:style-name=\"bad\" office:value-type"))),
            ("formula", canonical.Replace(anchor, anchor.Replace("office:value-type", "table:formula=\"of:=1+1\" office:value-type"))),
            ("external", canonical.Replace(anchor, anchor.Replace("office:value-type", "xlink:href=\"https://invalid.invalid/never-read\" office:value-type"))),
            ("zero-row-span", canonical.Replace("number-rows-spanned=\"2\"", "number-rows-spanned=\"0\"")),
            ("leading-zero", canonical.Replace("number-rows-spanned=\"2\"", "number-rows-spanned=\"02\"")),
            ("signed-row-span", canonical.Replace("number-rows-spanned=\"2\"", "number-rows-spanned=\"+2\"")),
            ("oversized-span", canonical.Replace("number-rows-spanned=\"2\"", "number-rows-spanned=\"501\"")),
            ("past-last-row", canonical.Replace("number-rows-spanned=\"2\"", "number-rows-spanned=\"500\"")),
            ("past-last-column", canonical.Replace("number-columns-spanned=\"3\"", "number-columns-spanned=\"50\""))
        };
        foreach (var (name, rows) in invalids)
        {
            var path = Path.Combine(root, name + ".ods"); Write(path, rows); candidates.Add(path);
        }
        var snapshots = candidates.Append(valid).ToDictionary(path => path, File.ReadAllBytes);
        foreach (var path in candidates)
        {
            using var data = new MemoryStream(snapshots[path], writable: false);
            var rejected = OdsPreviewReader.Read(data);
            Require(rejected.GridSheets.Count == 0 && rejected.Sheets is [var sheet] &&
                sheet.Rows.Any(row => row.Contains("22")), "malformed or unsupported rectangle retains cached text only: " + Path.GetFileName(path));
        }
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "desktop.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:ods-rectangle-fixture", root);
        var thread = store.CreateThread("ods-rectangle-fixture", "Fixture", "Read-only rectangle ODS", Selection);
        const string draft = "Independent unsent draft.";
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var inspector = new RightPanelTabs();
        var validChip = new InlineFileChip { File = new(Path.GetFileName(valid), valid, null, "", "DOC") };
        var peerChip = new InlineFileChip { File = new(Path.GetFileName(peer), peer, null, "", "DOC") };
        var links = new StackPanel { Children = { validChip, peerChip } };
        var host = new Grid { ColumnDefinitions = new("220,*"), Children = { links, inspector } };
        Grid.SetColumn(inspector, 1);
        var window = new Window { Width = 1280, Height = 780, Content = host, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(160);
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            var grid = inspector.FindControl<InspectorXlsxGrid>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var copy = inspector.FindControl<Button>("InspectorXlsxCopyCell")!;
            var rangeCopy = inspector.FindControl<Button>("InspectorXlsxCopyRange")!;
            Press((Button)peerChip.Content!, "physical malformed ODS peer");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && MountedText() && !toggle.IsEffectivelyVisible && !grid.IsEffectivelyVisible,
                "actual malformed rectangle cached text has no grid");
            Press((Button)validChip.Content!, "physical canonical ODS rectangle");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == valid && MountedText(), "actual canonical B2:D3 cached text mounts");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing && Original(), "existing read-only cached text and source bytes before changing selection");
            var textBefore = vm.InspectorFileText;
            Console.WriteLine("native ODS rectangle preflight: canonical B2:D3 cached text and malformed refused grids; source and draft unchanged");
            if (!toggle.IsEffectivelyVisible && !grid.IsEffectivelyVisible)
                Console.WriteLine("native ODS rectangle old outcome: explicit B2:D3 cached text has no native grid");
            Require(toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled, "native ODS rectangle red: complete canonical explicit B2:D3 rectangle needs mounted selectable grid");
            Press(toggle, "physical canonical rectangle grid toggle");
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && address.Text == "A1", "actual ODS grid from same cached workbook");
            Require(grid.Sheet?.Navigation is { RowCount: 4, ColumnCount: 5 }, "exact complete cached dimensions, no more cells");
            Press(Cell("D3"), "physical explicitly covered D3 resolves B2 anchor");
            Require(address.Text == "B2" && value.Text == "22" && copy.IsEffectivelyEnabled && SelectedExactly("B2", "C2", "D2", "B3", "C3", "D3"),
                "real covered D3 selects exact complete rectangular cached anchor");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("untouched rectangular copy");
            Shift(Key.Right, PhysicalKey.ArrowRight);
            Require(address.Text == "B2:E2" && SelectedExactly("B2", "C2", "D2", "E2", "B3", "C3", "D3", "E3"), "physical right extends exact covered B2:E2 without E4");
            Shift(Key.Down, PhysicalKey.ArrowDown);
            Require(address.Text == "B2:E4" && SelectedExactly("B2", "C2", "D2", "E2", "B3", "C3", "D3", "E3", "B4", "C4", "D4", "E4"),
                "frozen actual Shift+Down skips swallowed merged row and extends to E4");
            Require(!copy.IsEffectivelyEnabled && value.Text == "" && !vm.AllowInspectorXlsxRangeCopy && !grid.CanCopyRange && !rangeCopy.IsEffectivelyVisible &&
                await clipboard.TryGetTextAsync() == "untouched rectangular copy", "no new ODS range clipboard authority");
            Shift(Key.Up, PhysicalKey.ArrowUp); Shift(Key.Up, PhysicalKey.ArrowUp); Shift(Key.Down, PhysicalKey.ArrowDown);
            Shift(Key.Left, PhysicalKey.ArrowLeft); Shift(Key.Left, PhysicalKey.ArrowLeft);
            Require(address.Text == "B2:A2" && SelectedExactly("A2", "B2", "C2", "D2", "A3", "B3", "C3", "D3") && !copy.IsEffectivelyEnabled,
                "frozen physical reverse sequence contracts to A2 with whole merge covered");
            Arrow(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.None);
            Require(address.Text == "A2" && value.Text == "21" && SelectedExactly("A2") && copy.IsEffectivelyEnabled, "ordinary cached single selection remains exact");
            Press(copy, "physical original single-cell copy");
            Require(await clipboard.TryGetTextAsync() == "21", "cached copy returns exact ordinary value");
            Press(Cell("B2"), "physical fresh B2 anchor"); Shift(Key.Right, PhysicalKey.ArrowRight); Shift(Key.Down, PhysicalKey.ArrowDown);
            Require(address.Text == "B2:E4", "rectangle established before retiring view");
            Press(toggle, "physical return to unchanged cached text");
            WaitFor(() => fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible && vm.InspectorFileText == textBefore, "original text retained exactly");
            Press((Button)peerChip.Content!, "physical malformed peer after valid grid");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && MountedText() && !toggle.IsEffectivelyVisible && !grid.IsEffectivelyVisible, "malformed peer owns text, no stale rectangle");
            Press((Button)validChip.Content!, "physical canonical sheet fresh visit");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == valid && toggle.IsEffectivelyVisible, "fresh canonical visit");
            Press(toggle, "physical fresh grid");
            Require(address.Text == "A1" && SelectedExactly("A1") && Original(), "fresh visit resets selection and all source/draft/queue bytes remain unchanged");
            Console.WriteLine("native ODS rectangle accepted: explicit covered rows, physical mixed-axis navigation, malformed text fallback and unchanged source");

            bool MountedText() => fileLines.IsEffectivelyVisible && fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.Text is { } text && text.Contains("22", StringComparison.Ordinal));
            bool Original() => snapshots.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                store.GetThread(thread.ThreadId)?.Turns.Count == 0 && store.ReadComposerDraft(thread.ThreadId) == draft &&
                vm.ComposerText == draft && store.ReadComposerQueue().Count == 0;
            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            bool SelectedExactly(params string[] expected) => Cells().Where(button => button.Classes.Contains("selected")).Select(AutomationProperties.GetName)
                .OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null, "actual visible ODS cell " + label);
                return found!;
            }
            void Shift(Key key, PhysicalKey physical) => Arrow(key, physical, RawInputModifiers.Shift);
            void Arrow(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                Require(window.FocusManager?.GetFocusedElement() is Visual focused &&
                    (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused)), "actual mounted ODS grid owns input focus");
                window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); Pump(100);
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView(); Point? hit = null;
                WaitFor(() =>
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width*x, button.Bounds.Height*y), window) is { } point &&
                            window.InputHitTest(point) is Visual visual && (ReferenceEquals(button, visual) || button.IsVisualAncestorOf(visual)))
                        { hit = point; return true; }
                    return false;
                }, reason);
                window.MouseMove(hit!.Value); window.MouseDown(hit.Value, MouseButton.Left); window.MouseUp(hit.Value, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
        }

        static string CellText(string text) => "<table:table-cell office:value-type=\"string\"><text:p>" + text + "</text:p></table:table-cell>";
        static string Row(string contents) => "<table:table-row>" + contents + "</table:table-row>";
        static void Write(string path, string rows)
        {
            using var stream = File.Create(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
            Put("mimetype", "application/vnd.oasis.opendocument.spreadsheet", CompressionLevel.NoCompression);
            Put("content.xml", """
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                    xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                    xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                    xmlns:xlink="http://www.w3.org/1999/xlink">
                  <office:body><office:spreadsheet><table:table table:name="Merged rectangle">
                """ + rows + """
                  </table:table></office:spreadsheet></office:body></office:document-content>
                """);
            void Put(string name, string text, CompressionLevel compression = CompressionLevel.Optimal)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name, compression).Open()); writer.Write(text);
            }
        }
    }
}
