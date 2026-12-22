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
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen sheet-cells.test.ts:106: horizontal range from merged A1:C1 past hidden D1.
    internal static async Task NativeXlsxGridRange()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-xlsx-grid-range-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var xlsx = Path.Combine(root, "fixture.xlsx");
            using (var archive = new ZipArchive(File.Create(xlsx), ZipArchiveMode.Create))
            {
                Put("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                    </Types>
                    """);
                Put("_rels/.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """);
                Put("xl/workbook.xml", """
                    <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                      <sheets><sheet name="Grid fixture" sheetId="1" r:id="sheet"/></sheets>
                    </workbook>
                    """);
                Put("xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="sheet" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                    </Relationships>
                    """);
                Put("xl/worksheets/sheet1.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                      <cols><col min="4" max="4" hidden="1"/></cols>
                      <sheetData>
                        <row r="1"><c r="A1" t="inlineStr"><is><t>Grid header</t></is></c><c r="D1"><v>400</v></c><c r="E1"><v>42</v></c><c r="F1"><v>55</v></c></row>
                        <row r="2"><c r="A2"><v>20</v></c><c r="F2"><v>60</v></c></row>
                      </sheetData>
                      <mergeCells count="1"><mergeCell ref="A1:C1"/></mergeCells>
                    </worksheet>
                    """);
                void Put(string name, string content)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                    writer.Write(content);
                }
            }
            var bytes = File.ReadAllBytes(xlsx);
            var other = Path.Combine(root, "other.txt");
            File.WriteAllText(other, "Unrelated source text.");
            // This persistent fixture must never start provider discovery or
            // update traffic. Configure the empty local picker before the VM.
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:xlsx-grid-range-fixture", root);
            var thread = store.CreateThread("xlsx-grid-range-fixture", "Fixture", "Read-only worksheet", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert fixture process explicitly disables app updates before constructing persistent workspace");
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            vm.ActiveThread = thread;
            var inspector = new RightPanelTabs();
            var xlsxChip = new InlineFileChip { File = new(Path.GetFileName(xlsx), xlsx, null, "", "DOC") };
            var otherChip = new InlineFileChip { File = new(Path.GetFileName(other), other, null, "", "DOC") };
            var links = new StackPanel { Children = { xlsxChip, otherChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(160);
            Press((Button)xlsxChip.Content!, "physical authorized local XLSX chip");
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && fileLines.IsEffectivelyVisible &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text is { } text &&
                    text.Contains("Grid header", StringComparison.Ordinal) && text.Contains("42", StringComparison.Ordinal) &&
                    text.Contains("55", StringComparison.Ordinal)) &&
                vm.InspectorFileText.Contains("42", StringComparison.Ordinal),
                "the exact owned single-sheet workbook already opens in the mounted native read-only text preview");
            Require(!vm.InspectorFileText.Contains("1+1", StringComparison.Ordinal) && !vm.CanStartInspectorTextEdit &&
                !vm.IsInspectorTextEditing && File.ReadAllBytes(xlsx).SequenceEqual(bytes),
                "preflight proves original cached values and no formula or file editing");
            var originalText = vm.InspectorFileText;
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            Press(toggle, "physical XLSX grid toggle");
            var grid = inspector.FindControl<Control>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var copy = inspector.FindControl<Button>("InspectorXlsxCopyCell")!;
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && address.Text == "A1",
                "grid mounts from the same cached sheet");
            Press(Cell("A1"), "physical visible merged A1 cell");
            Require(address.Text == "A1" && value.Text == "Grid header" && copy.IsEffectivelyEnabled &&
                Cell("A1").Classes.Contains("selected") && Cell("B1").Classes.Contains("selected") &&
                Cell("C1").Classes.Contains("selected") && !Cell("E1").Classes.Contains("selected") &&
                !Cells().Any(button => AutomationProperties.GetName(button) == "D1") &&
                File.ReadAllBytes(xlsx).SequenceEqual(bytes), "mounted preflight: merged A1:C1 selected, hidden D omitted and saved E1 visible");
            Console.WriteLine("native XLSX range preflight: actual owned grid selected merged A1:C1, hidden D1 omitted, E1 visible, unchanged bytes");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("before range copy");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            if (address.Text == "A1" && !Cell("E1").Classes.Contains("selected"))
                Console.WriteLine("native XLSX range old outcome: physical Shift+Right leaves merged A1:C1 selected without extending to E1");
            Require(address.Text == "A1:E1" && Cell("A1").Classes.Contains("selected") &&
                Cell("B1").Classes.Contains("selected") && Cell("C1").Classes.Contains("selected") &&
                Cell("E1").Classes.Contains("selected") && !Cell("F1").Classes.Contains("selected"),
                "native XLSX range red: physical Shift+Right must extend the merged A1 anchor across hidden D to E1");
            Require(!copy.IsEffectivelyEnabled && value.Text == "" && await clipboard.TryGetTextAsync() == "before range copy",
                "a horizontal range does not present or copy a single cached value as the range");
            Arrow(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Require(address.Text == "A1" && value.Text == "Grid header" && copy.IsEffectivelyEnabled &&
                !Cell("E1").Classes.Contains("selected"), "Shift+Left shrinks exactly to the original merged anchor");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Arrow(Key.Right, PhysicalKey.ArrowRight);
            Require(address.Text == "F1" && value.Text == "55" && copy.IsEffectivelyEnabled &&
                !Cell("A1").Classes.Contains("selected") && !Cell("E1").Classes.Contains("selected"),
                "plain Right moves from range focus E1 and collapses to F1");
            Press(copy, "physical copy of the collapsed F1 cell");
            Require(await clipboard.TryGetTextAsync() == "55", "normal single-cell cached copy remains unchanged");
            Press(Cell("A1"), "physical merged anchor before range reset");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Require(address.Text == "A1:E1", "range re-established before leaving visit");
            Press(toggle, "physical return to text preview");
            Require(fileLines.IsEffectivelyVisible && vm.InspectorFileText == originalText, "text projection remains unchanged");
            Press((Button)otherChip.Content!, "physical unrelated file");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == other, "different file owns inspector");
            Press((Button)xlsxChip.Content!, "physical original workbook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && toggle.IsEffectivelyVisible, "new workbook visit");
            Press(toggle, "physical grid on new visit");
            Require(address.Text == "A1" && copy.IsEffectivelyEnabled && !Cell("E1").Classes.Contains("selected") &&
                File.ReadAllBytes(xlsx).SequenceEqual(bytes) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "range is retired on visit without workbook mutations or prompt");
            Console.WriteLine("native XLSX range accepted: physical horizontal extend, shrink, collapse, copy guard and visit reset");

            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
                    $"visible physical worksheet cell {label}");
                return found!;
            }
            void Arrow(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                Require(window!.FocusManager?.GetFocusedElement() is Visual focused &&
                    (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused)), "the actual grid owns keyboard focus");
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(100);
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView();
                Point? hit = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 || button.Bounds.Height <= 0 ||
                        button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window!) is not { } point ||
                        window!.InputHitTest(point) is not Visual visual ||
                        !(ReferenceEquals(button, visual) || button.IsVisualAncestorOf(visual))) return false;
                    hit = point;
                    return true;
                }, reason);
                window!.MouseMove(hit!.Value);
                window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left);
                Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }
    }
}
