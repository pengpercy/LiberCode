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
    // Frozen sheet-cells.test.ts:72, mixed Shift+Arrow sequence around B2:D3.
    internal static async Task NativeXlsxGridRectangle()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-xlsx-grid-rectangle-");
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
                      <sheetData>
                        <row r="1"><c r="A1" t="inlineStr"><is><t>Grid header</t></is></c><c r="E1"><v>42</v></c><c r="F1"><v>55</v></c></row>
                        <row r="2"><c r="A2"><v>21</v></c><c r="B2"><v>22</v></c><c r="E2"><v>25</v></c><c r="F2"><v>26</v></c></row>
                        <row r="3"><c r="A3"><v>31</v></c><c r="E3"><v>35</v></c><c r="F3"><v>36</v></c></row>
                        <row r="4"><c r="A4"><v>41</v></c><c r="B4"><v>42</v></c><c r="C4"><v>43</v></c><c r="D4"><v>44</v></c><c r="E4"><v>45</v></c><c r="F4"><v>46</v></c></row>
                      </sheetData>
                      <mergeCells count="1"><mergeCell ref="B2:D3"/></mergeCells>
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
            store.WriteSetting("project.location:xlsx-grid-rectangle-fixture", root);
            var thread = store.CreateThread("xlsx-grid-rectangle-fixture", "Fixture", "Read-only worksheet", Selection);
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
            Press(Cell("B2"), "physical visible B2 merged anchor");
            Require(address.Text == "B2" && value.Text == "22" && copy.IsEffectivelyEnabled &&
                SelectedExactly("B2", "C2", "D2", "B3", "C3", "D3") &&
                File.ReadAllBytes(xlsx).SequenceEqual(bytes), "mounted B2:D3 merge selected as a single cached anchor");
            Shift(Key.Right, PhysicalKey.ArrowRight);
            Require(address.Text == "B2:E2" && Cell("E2").Classes.Contains("selected") &&
                Cell("B2").Classes.Contains("selected") && Cell("D3").Classes.Contains("selected") &&
                !Cell("E4").Classes.Contains("selected") && !copy.IsEffectivelyEnabled,
                "mounted horizontal feature already moves B2 to E2 without selecting E4");
            Console.WriteLine("native XLSX rectangle preflight: owned B2:D3 merge and physical Shift+Right to E2, no E4 selection, unchanged bytes");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("before rectangular selection");
            Shift(Key.Down, PhysicalKey.ArrowDown);
            if (address.Text == "B2:E2" && !Cell("E4").Classes.Contains("selected"))
                Console.WriteLine("native XLSX rectangle old outcome: physical Shift+Down leaves horizontal B2:E2 range without selecting E4");
            Require(address.Text == "B2:E4" &&
                SelectedExactly("B2", "C2", "D2", "E2", "B3", "C3", "D3", "E3", "B4", "C4", "D4", "E4"),
                "native XLSX rectangle red: physical Shift+Down must step beyond merged coverage and extend B2:E2 to E4");
            Require(!copy.IsEffectivelyEnabled && value.Text == "" &&
                await clipboard.TryGetTextAsync() == "before rectangular selection",
                "a rectangular range does not copy or misrepresent a single cached cell");
            Shift(Key.Up, PhysicalKey.ArrowUp);
            Shift(Key.Up, PhysicalKey.ArrowUp);
            Shift(Key.Down, PhysicalKey.ArrowDown);
            Shift(Key.Left, PhysicalKey.ArrowLeft);
            Shift(Key.Left, PhysicalKey.ArrowLeft);
            Require(address.Text == "B2:A2" &&
                SelectedExactly("A2", "B2", "C2", "D2", "A3", "B3", "C3", "D3") &&
                !copy.IsEffectivelyEnabled, "frozen mixed sequence shrinks to A2 focus while the merge remains fully covered");
            Arrow(Key.Left, PhysicalKey.ArrowLeft);
            Require(address.Text == "A2" && value.Text == "21" && copy.IsEffectivelyEnabled && SelectedExactly("A2"),
                "plain Left collapses from the range focus at the admitted left boundary");
            Press(copy, "physical cached single-cell copy after rectangle");
            Require(await clipboard.TryGetTextAsync() == "21", "normal cached single-cell copy remains unchanged");
            Press(Cell("B2"), "physical merge anchor before visit reset");
            Shift(Key.Right, PhysicalKey.ArrowRight);
            Shift(Key.Down, PhysicalKey.ArrowDown);
            Require(address.Text == "B2:E4", "rectangle re-established before leaving visit");
            Press(toggle, "physical return to existing text preview");
            Require(fileLines.IsEffectivelyVisible && vm.InspectorFileText == originalText, "text projection remains unchanged");
            Press((Button)otherChip.Content!, "physical unrelated file");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == other, "different file owns inspector");
            Press((Button)xlsxChip.Content!, "physical original workbook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && toggle.IsEffectivelyVisible, "new workbook visit");
            Press(toggle, "physical grid on new visit");
            Require(address.Text == "A1" && copy.IsEffectivelyEnabled && SelectedExactly("A1") &&
                File.ReadAllBytes(xlsx).SequenceEqual(bytes) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "rectangular selection retires on visit without workbook writes or prompt");
            Console.WriteLine("native XLSX rectangle accepted: physical merged two-axis extend and shrink, clipboard guard, collapse and visit reset");

            bool SelectedExactly(params string[] expected) =>
                Cells().Where(button => button.Classes.Contains("selected")).Select(AutomationProperties.GetName)
                    .OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            void Shift(Key key, PhysicalKey physical) => Arrow(key, physical, RawInputModifiers.Shift);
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
