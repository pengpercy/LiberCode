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
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen sheet-cells.test.ts:90 and :114. Exact two contraction
    // sequences on cached coordinates; sheet edge is native bounded H,
    // not the browser engine's full spreadsheet extent.
    internal static void NativeXlsxMergeContraction()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "xlsx-merge-contraction", draft = "Keep independent unsent draft.";
        const string sentinel = "Original isolated merge clipboard.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var chain = Path.Combine(checkout, "chain.xlsx");
        var jump = Path.Combine(checkout, "jump.xlsx");
        var edge = Path.Combine(checkout, "edge.xlsx");
        var peer = Path.Combine(checkout, "peer.txt");
        WriteWorkbook(chain, """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1"><v>11</v></c><c r="B1"><v>12</v></c><c r="C1"><v>13</v></c><c r="F1"><v>16</v></c></row>
                <row r="2"><c r="A2"><v>21</v></c><c r="B2"><v>22</v></c><c r="C2"><v>23</v></c><c r="D2"><v>24</v></c></row>
              </sheetData>
              <mergeCells count="2"><mergeCell ref="C1:E1"/><mergeCell ref="D2:F2"/></mergeCells>
            </worksheet>
            """);
        WriteWorkbook(jump, """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1"><v>11</v></c><c r="B1"><v>12</v></c><c r="C1"><v>13</v></c></row>
                <row r="2"><c r="A2"><v>21</v></c><c r="D2"><v>24</v></c><c r="E2"><v>25</v></c></row>
              </sheetData>
              <mergeCells count="1"><mergeCell ref="C1:E1"/></mergeCells>
            </worksheet>
            """);
        WriteWorkbook(edge, """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1"><v>11</v></c><c r="E1"><v>15</v></c><c r="F1"><v>16</v></c></row>
                <row r="2"><c r="A2"><v>21</v></c><c r="H2"><v>28</v></c></row>
              </sheetData>
              <mergeCells count="1"><mergeCell ref="F1:H1"/></mergeCells>
            </worksheet>
            """);
        File.WriteAllText(peer, "Independent peer source.\n");
        var originals = new[] { chain, jump, edge, peer }.ToDictionary(path => path, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Merged selection contraction", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
            "isolated Linux native cached worksheet regression");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no provider can execute");
        var panel = new RightPanelTabs { Width = 900, DataContext = vm };
        var window = new Window { Width = 1120, Height = 820, Content = panel, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => panel.IsAttachedToVisualTree() && panel.IsEffectivelyVisible && window.IsActive,
                "actual direct native inspector is attached and active");
            vm.SelectInspectorTabCommand.Execute("Files");
            var grid = panel.FindControl<InspectorXlsxGrid>("InspectorXlsxGrid")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var address = panel.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var toggle = panel.FindControl<Button>("InspectorXlsxGridToggle")!;
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var first = OpenGrid(chain, 6);
            Require(first.Navigation!.Anchor(new(1, 5)) == new XlsxGridCell(1, 3) &&
                first.Navigation.Anchor(new(2, 6)) == new XlsxGridCell(2, 4),
                "exact frozen two disjoint merges C1:E1 and D2:F2 admitted");
            Press(Cell("A1"), "actual A1 selection");
            Press(Cell("F2"), "actual raw F2 Shift-click endpoint", RawInputModifiers.Shift);
            Require(SelectionIs(first, "A1:F2", ["A1","B1","C1","D1","E1","F1","A2","B2","C2","D2","E2","F2"]) &&
                !grid.CanCopyCell && !grid.CanCopyRange && Read() == sentinel && Unchanged(),
                "exact frozen chain input A1:F2, raw covered endpoint retained and merged copy refused");
            Arrow(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Require(SelectionIs(first, "A1:B2", ["A1","B1","A2","B2"]) &&
                !grid.CanCopyCell && grid.CanCopyRange && Read() == sentinel && Unchanged(),
                "one physical Shift+Left contracts chain past both merges to exact raw B2 and four selected cells");
            var retired = Cell("B2");
            Back();
            Require(!retired.IsAttachedToVisualTree() && grid.Sheet is null, "chain visit retires prior cells");

            var second = OpenGrid(jump, 5);
            Require(second.Navigation!.Anchor(new(1, 5)) == new XlsxGridCell(1, 3),
                "exact frozen standalone C1:E1 merge on 2x5 sheet");
            Press(Cell("D2"), "actual D2 original anchor");
            Arrow(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Shift);
            Require(SelectionIs(second, "D2:D1", ["C1","D1","E1","C2","D2","E2"]) &&
                !grid.CanCopyRange && Unchanged(), "actual Shift+Up covers C1:E1 merge from D2");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Shift);
            Require(SelectionIs(second, "D2:E1", ["C1","D1","E1","C2","D2","E2"]) &&
                !grid.CanCopyRange && Read() == sentinel && Unchanged(),
                "actual Ctrl+Shift+Right retains D2 anchor, exact raw E1 cached edge");
            Arrow(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Require(SelectionIs(second, "D2:D1", ["C1","D1","E1","C2","D2","E2"]) &&
                !grid.CanCopyCell && !grid.CanCopyRange && Read() == sentinel && Unchanged(),
                "frozen contraction retains raw D1 focus even when displayed covered rectangle stays equal");
            Back();

            var third = OpenGrid(edge, 8);
            Require(third.Navigation!.Anchor(new(1, 8)) == new XlsxGridCell(1, 6),
                "native cached sheet right edge is exact F1:H1 merge");
            Press(Cell("F1"), "actual merged anchor at native right edge");
            Require(SelectionIs(third, "F1", ["F1","G1","H1"]) && grid.CanCopyCell &&
                !grid.CanCopyRange && grid.SelectedValue == "16", "actual collapsed edge selection and cached value");
            for (var i = 0; i < 2; i++)
            {
                Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
                Require(SelectionIs(third, "F1", ["F1","G1","H1"]) && grid.CanCopyCell &&
                    !grid.CanCopyRange && grid.SelectedValue == "16" && Read() == sentinel && Unchanged(),
                    "physical Shift+Right cannot step past bounded merge edge, never wraps or expands");
            }
            Back();
            Open(peer);
            WaitFor(() => vm.InspectorFileLines.Any(line => line.Text == "Independent peer source.") &&
                !grid.IsEffectivelyVisible && grid.Sheet is null, "actual peer source owns inspector; old grid retired");
            Back();
            var again = OpenGrid(chain, 6);
            Require(SelectionIs(again, "A1", ["A1"]) && grid.CanCopyCell && !grid.CanCopyRange &&
                Read() == sentinel && Unchanged(), "new visit starts fresh original single-cell range with unchanged clipboard and originals");
            Console.WriteLine("native XLSX merge contraction accepted: physical chain shrink and raw merged endpoint, bounded edge no-wrap, exact copy gates and visit retirement");

            bool SelectionIs(XlsxSheetPreview sheet, string expected, string[] cells) =>
                ReferenceEquals(grid.Sheet, sheet) && ReferenceEquals(vm.InspectorXlsxGridSheet, sheet) &&
                grid.IsEffectivelyVisible && grid.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), grid) &&
                grid.SelectedAddress == expected && address.Text == expected &&
                Cells().Where(button => button.Classes.Contains("selected")).Select(AutomationProperties.GetName)
                    .OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(cells.OrderBy(name => name, StringComparer.Ordinal));
            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
                    "actual mounted worksheet cell " + label);
                return found!;
            }
            void Open(string path)
            {
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(path), path, null, "", ""));
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible,
                    "authorized existing local file opens in current inspector");
            }
            XlsxSheetPreview OpenGrid(string path, int cols)
            {
                Open(path);
                WaitFor(() => vm.HasInspectorXlsxGrid && toggle.IsEffectivelyVisible && lines.IsEffectivelyVisible &&
                    !vm.IsInspectorXlsxGridVisible, "current local XLSX ordinary text offers grid");
                Press(toggle, "physical current XLSX grid toggle");
                WaitFor(() => grid.IsEffectivelyVisible && grid.Sheet is { Truncated: false, Navigation: { RowCount: 2 } nav } &&
                    nav.ColumnCount == cols && ReferenceEquals(grid.Sheet, vm.InspectorXlsxGridSheet) &&
                    !lines.IsEffectivelyVisible && grid.SelectedAddress == "A1" && !vm.IsInspectorTextEditing &&
                    !vm.CanStartInspectorTextEdit, "exact complete bounded current cached grid");
                Press(Cell("A1"), "physical initial A1 owns native grid focus");
                return grid.Sheet!;
            }
            void Back()
            {
                Press(panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand)), "physical Files Back");
                WaitFor(() => !vm.IsFileViewerVisible && !grid.IsEffectivelyVisible && grid.Sheet is null,
                    "current inspector viewer and grid retire");
            }
            void Arrow(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                Require(grid.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), grid),
                    "actual current cached grid exclusively owns physical keyboard input");
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(100);
            }
            void Press(Button button, string reason, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                Point? point = null;
                button.BringIntoView();
                WaitFor(() =>
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width*x, button.Bounds.Height*y), window) is { } target &&
                            window.InputHitTest(target) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                        { point = target; return true; }
                    return false;
                }, reason);
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left, modifiers);
                window.MouseUp(point.Value, MouseButton.Left, modifiers); Pump(100);
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            bool Unchanged() => originals.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static void WriteWorkbook(string path, string sheet)
        {
            using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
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
                  <sheets><sheet name="Range fixture" sheetId="1" r:id="sheet"/></sheets>
                </workbook>
                """);
            Put("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="sheet" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            Put("xl/worksheets/sheet1.xml", sheet);
            void Put(string name, string content)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.NoCompression).Open());
                writer.Write(content);
            }
        }
    }
}
