using System.IO.Compression;
using System.Reflection;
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
    // Independent native UX repair. The frozen T3 Spreadsheet stays in its
    // grid when changing sheets; no dedicated frozen row is claimed here.
    internal static async Task NativeXlsxSheetGridBoundaries()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-xlsx-sheet-grid-boundaries-");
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
                      <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                      <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                      <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                      <Override PartName="/xl/worksheets/sheet4.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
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
                      <sheets><sheet name="Budget fixture" sheetId="1" r:id="rId1"/>
                              <sheet name="Inventory fixture" sheetId="2" r:id="rId2"/>
                              <sheet name="Summary fixture" sheetId="3" r:id="rId3"/>
                              <sheet name="Invalid fixture" sheetId="4" r:id="rId4"/></sheets>
                    </workbook>
                    """);
                Put("xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                      <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                      <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/>
                      <Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet4.xml"/>
                    </Relationships>
                    """);
                Put("xl/worksheets/sheet1.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                      <row r="1"><c r="A1" t="inlineStr"><is><t>Budget saved value</t></is></c><c r="B1"><v>42</v></c></row>
                      <row r="2"><c r="A2" t="inlineStr"><is><t>January</t></is></c><c r="B2"><v>12</v></c></row>
                    </sheetData></worksheet>
                    """);
                Put("xl/worksheets/sheet2.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                      <row r="1"><c r="A1" t="inlineStr"><is><t>Inventory saved value</t></is></c><c r="B1"><v>7</v></c></row>
                      <row r="2"><c r="A2" t="inlineStr"><is><t>Widgets</t></is></c><c r="B2"><v>91</v></c></row>
                    </sheetData></worksheet>
                    """);
                Put("xl/worksheets/sheet3.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                      <row r="1"><c r="A1" t="inlineStr"><is><t>Summary saved value</t></is></c><c r="B1"><v>19</v></c></row>
                      <row r="2"><c r="A2" t="inlineStr"><is><t>Totals</t></is></c><c r="B2"><v>73</v></c></row>
                      <row r="10000"><c r="A10000"><v>99</v></c></row>
                    </sheetData></worksheet>
                    """);
                Put("xl/worksheets/sheet4.xml", """
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><dimension ref="A1"/></worksheet>
                    """);
                void Put(string name, string content)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                    writer.Write(content);
                }
            }
            var bytes = File.ReadAllBytes(xlsx);
            var note = Path.Combine(root, "other.txt");
            File.WriteAllText(note, "unrelated local note\n");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:xlsx-sheet-grid-fixture", root);
            var thread = store.CreateThread("xlsx-sheet-grid-fixture", "Fixture", "Read-only sheet navigation", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "the inert local workbook fixture disables background updates");
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            vm.ActiveThread = thread;
            var inspector = new RightPanelTabs();
            var chip = new InlineFileChip { File = new(Path.GetFileName(xlsx), xlsx, null, "", "DOC") };
            var noteChip = new InlineFileChip { File = new(Path.GetFileName(note), note, null, "", "DOC") };
            var links = new StackPanel { Children = { chip, noteChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(160);
            Press((Button)chip.Content!, "physical authorized local XLSX chip");
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            var grid = inspector.FindControl<Control>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var picker = inspector.FindControl<ComboBox>("InspectorXlsxSheetChoice")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && fileLines.IsEffectivelyVisible &&
                vm.InspectorFileText.Contains("Budget saved value", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("…", StringComparison.Ordinal) &&
                picker.Items.Cast<object>().Select(SheetLabel)
                    .SequenceEqual(["Budget fixture", "Inventory fixture", "Summary fixture", "Invalid fixture"]) &&
                SheetLabel(picker.SelectedItem) == "Budget fixture" && toggle.IsEffectivelyVisible,
                "complete first worksheet initially offers grid without dropping text summary hint");
            Press(toggle, "physical initial first-sheet grid toggle");
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible &&
                address.Text == "A1" && value.Text == "Budget saved value", "initial first-sheet grid actually mounts");
            Press(Cell("B2"), "physical first numeric cell");
            Require(address.Text == "B2" && value.Text == "12", "initial first-sheet cached numeric cell");

            PickSheet("Summary fixture");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Summary fixture" &&
                vm.InspectorFileText.Contains("Totals\t73", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("…", StringComparison.Ordinal) &&
                !vm.InspectorFileText.Contains("Budget saved value", StringComparison.Ordinal) &&
                fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible && !toggle.IsEffectivelyVisible,
                "genuinely truncated sheet shows only its own text prefix and no grid");
            PickSheet("Inventory fixture");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Inventory fixture" &&
                vm.InspectorFileText.Contains("Widgets\t91", StringComparison.Ordinal) &&
                fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible && toggle.IsEffectivelyVisible,
                "truncated sheet clears grid intent before next valid sheet");
            Press(toggle, "physical reenter valid grid");
            WaitFor(() => grid.IsEffectivelyVisible && address.Text == "A1", "explicit valid grid reopens");
            Press(Cell("B2"), "physical second numeric cell");
            Require(value.Text == "91", "second cached value before invalid sheet");

            PickSheet("Invalid fixture");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Invalid fixture" &&
                vm.InspectorFileText == "无法预览此工作表。" &&
                fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible && !toggle.IsEffectivelyVisible,
                "failed sheet never presents previous worksheet values");
            PickSheet("Budget fixture");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Budget fixture" &&
                vm.InspectorFileText.Contains("Budget saved value", StringComparison.Ordinal) &&
                fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible && toggle.IsEffectivelyVisible,
                "failed sheet clears grid intent before returning to first");
            Press(toggle, "physical first grid after failure");
            WaitFor(() => grid.IsEffectivelyVisible && address.Text == "A1", "first sheet grid can be explicitly recovered");
            Press((Button)noteChip.Content!, "physical switch to unrelated owned text file");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == note &&
                vm.InspectorFileText.Contains("unrelated local note", StringComparison.Ordinal) &&
                !grid.IsEffectivelyVisible && !picker.IsEffectivelyVisible && !toggle.IsEffectivelyVisible,
                "owner switch clears mode and old sheet values");

            Press((Button)chip.Content!, "physical reopen worksheet owner");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && fileLines.IsEffectivelyVisible &&
                vm.InspectorFileText.Contains("Budget saved value", StringComparison.Ordinal) &&
                !grid.IsEffectivelyVisible && toggle.IsEffectivelyVisible &&
                SheetLabel(picker.SelectedItem) == "Budget fixture",
                "reopening starts first text and again offers first grid");
            Press(toggle, "physical reopened first-sheet grid");
            WaitFor(() => grid.IsEffectivelyVisible && address.Text == "A1" && value.Text == "Budget saved value",
                "reopened first-sheet grid mounts at its own cached A1");
            Require(File.ReadAllBytes(xlsx).SequenceEqual(bytes) && File.ReadAllText(note) == "unrelated local note\n" &&
                !vm.CanStartInspectorTextEdit && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "all workbook and owner actions are read-only");
            Console.WriteLine("native XLSX sheet grid boundaries accepted: initial and reopened first grid, true truncation and malformed worksheet fallback, source ZIP unchanged");

            static string? SheetLabel(object? item) =>
                item as string ?? item?.GetType().GetProperty("Name")?.GetValue(item) as string;

            void PickSheet(string name)
            {
                picker.BringIntoView();
                var point = PhysicalHit(picker, window!, "actual worksheet chooser owns pointer hit");
                window!.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                ComboBoxItem? item = null;
                WaitFor(() => picker.IsDropDownOpen && (item = window.OpenedPopups.Select(popup => popup.Child).OfType<Visual>()
                    .SelectMany(popupRoot => popupRoot.GetVisualDescendants()).Concat(picker.GetVisualDescendants()).OfType<ComboBoxItem>()
                    .Distinct().SingleOrDefault(choice => choice.IsEffectivelyVisible && SheetLabel(choice.Content) == name)) is
                        { Bounds: { Width: > 0, Height: > 0 } }, "exact requested worksheet is a real native popup target");
                var itemHost = TopLevel.GetTopLevel(item!) ?? throw new InvalidOperationException("Worksheet choice has no popup host.");
                var click = PhysicalHit(item!, itemHost, "actual popup pointer hits requested worksheet row");
                itemHost.MouseMove(click); itemHost.MouseDown(click, MouseButton.Left); itemHost.MouseUp(click, MouseButton.Left);
                Pump(100);
            }

            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = grid.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell") &&
                    AutomationProperties.GetName(button) == label)) is not null,
                    $"visible physical worksheet cell {label}");
                return found!;
            }

            void Press(Button button, string reason)
            {
                button.BringIntoView();
                var hit = PhysicalHit(button, window!, reason);
                window!.MouseMove(hit);
                window.MouseDown(hit, MouseButton.Left);
                window.MouseUp(hit, MouseButton.Left);
                Pump(120);
            }

            static Point PhysicalHit(Control surface, TopLevel top, string reason)
            {
                Point? located = null;
                WaitFor(() =>
                {
                    if (surface is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } })
                        return false;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                        {
                            if (surface.TranslatePoint(new Point(surface.Bounds.Width * x, surface.Bounds.Height * y), top) is not { } point)
                                continue;
                            if (top.InputHitTest(point) is Visual hit &&
                                (ReferenceEquals(hit, surface) || surface.IsVisualAncestorOf(hit)))
                            {
                                located = point;
                                return true;
                            }
                        }
                    return false;
                }, reason);
                return located!.Value;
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
