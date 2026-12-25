using System.IO.Compression;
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
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Spreadsheet.tsx:596-609 uses Shift pointerDown to extend
    // from the existing selection anchor. Native ordinary cached XLSX only.
    // No hyperlink support, browser canvas/drag, or new clipboard authority.
    internal static void NativeXlsxShiftClick()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "xlsx-shift-click", draft = "Keep original unsent draft.";
        const string ordinaryName = "ordinary.xlsx", peerName = "notes.txt";
        const string sentinel = "Clipboard belongs to the isolated range fixture.";
        const string rangeName = "InspectorXlsxCopyRange";
        const string expected = "Alpha\t42\n\tBeta";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var ordinary = Path.Combine(checkout.FullName, ordinaryName);
        var peer = Path.Combine(checkout.FullName, peerName);
        WriteWorkbook(ordinary, """
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <cols><col min="7" max="7" hidden="1"/></cols>
              <sheetData>
                <row r="1"><c r="A1" t="inlineStr"><is><t>Alpha</t></is></c><c r="B1"><v>42</v></c>
                  <c r="C1" t="inlineStr"><is><t>embedded&#x9;tab</t></is></c><c r="D1"><v>11</v></c>
                  <c r="E1" t="inlineStr"><is><t>Merged heading</t></is></c><c r="G1"><v>701</v></c><c r="H1"><v>801</v></c></row>
                <row r="2"><c r="B2" t="inlineStr"><is><t>Beta</t></is></c>
                  <c r="C2" t="inlineStr"><is><t>embedded&#xA;newline</t></is></c><c r="D2"><v>12</v></c>
                  <c r="E2"><v>52</v></c><c r="F2"><v>62</v></c><c r="G2"><v>702</v></c><c r="H2"><v>802</v></c></row>
                <row r="3"><c r="A3"><v>13</v></c><c r="C3" t="inlineStr"><is><t>embedded&#x7F;control</t></is></c><c r="D3"><v>13</v></c></row>
                <row r="4" hidden="1"><c r="A4"><v>404</v></c></row>
                <row r="5"><c r="A5"><v>15</v></c><c r="H5"><v>805</v></c></row>
              </sheetData>
              <mergeCells count="1"><mergeCell ref="E1:F1"/></mergeCells>
            </worksheet>
            """);
        File.WriteAllText(peer, "ordinary unrelated peer note\n");
        var originals = new[] { ordinary, peer }.ToDictionary(path => path, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Cached worksheet Shift click", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
            "isolated fixture explicitly prevents updates and outbound Git");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var panel = new RightPanelTabs { Width = 900, DataContext = vm };
        var window = new Window { Width = 1120, Height = 820, Content = panel, DataContext = vm };
        window.Show(); window.Activate();
        try
        {
            var grid = panel.FindControl<InspectorXlsxGrid>("InspectorXlsxGrid")!;
            var fileLines = panel.FindControl<ItemsControl>("FileLines")!;
            var address = panel.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = panel.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var singleCopy = panel.FindControl<Button>("InspectorXlsxCopyCell")!;
            var toggle = panel.FindControl<Button>("InspectorXlsxGridToggle")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
            vm.SelectInspectorTabCommand.Execute("Files");
            Write(sentinel);
            Require(Read() == sentinel, "actual clipboard sentinel established");
            OpenGrid(ordinaryName, ordinary);
            var sheet = grid.Sheet!;
            var nav = sheet.Navigation!;
            Require(!sheet.Truncated && nav.IsVisibleRow(1) && nav.IsVisibleRow(2) &&
                nav.IsVisibleColumn(1) && nav.IsVisibleColumn(2) &&
                new XlsxGridCell[] { new(1, 1), new(1, 2), new(2, 1), new(2, 2) }.All(cell => nav.Anchor(cell) == cell) &&
                sheet.ValueAt(new(1, 1)) == "Alpha" && sheet.ValueAt(new(1, 2)) == "42" &&
                sheet.ValueAt(new(2, 1)) == "" && sheet.ValueAt(new(2, 2)) == "Beta" &&
                vm.InspectorFileText.Contains("Alpha", StringComparison.Ordinal) && vm.InspectorFileText.Contains("Beta", StringComparison.Ordinal),
                "complete exact owned local cached sheet retains each ordinary literal including missing blank cell");
            Press(Cell("A1"), "physical A1 ordinary cached cell");
            Require(grid.SelectedAddress == "A1" && value.Text == "Alpha" && singleCopy.IsEffectivelyEnabled,
                "existing actual single-cell action available before range selection");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Arrow(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "A1:B2" && address.Text == "A1:B2" &&
                SelectedExactly("A1", "B1", "A2", "B2") && !singleCopy.IsEffectivelyEnabled &&
                value.Text == "" && ReferenceEquals(grid.Sheet, sheet) &&
                ReferenceEquals(sheet, vm.InspectorXlsxGridSheet) && Read() == sentinel && Unchanged(),
                "actual physical Shift rectangle owns exactly four unmerged cached visible cells, including A2 blank, with no clipboard or source mutation");
            Require(RangeCopy() is { IsEffectivelyEnabled: true },
                "existing actual keyboard rectangle offers its unchanged bounded explicit copy action");
            Press(Cell("A1"), "physical A1 resets keyboard range");
            Require(grid.SelectedAddress == "A1" && SelectedExactly("A1") && Read() == sentinel,
                "real plain pointer resets the selection immediately before Shift-click");
            Console.WriteLine("native XLSX Shift-click preflight: exact cached A1/B1/A2/B2 and physical keyboard rectangle, plain pointer reset, current mounted grid and clipboard sentinel");

            string? shiftedAddressOnPress = null;
            Press(Cell("B2"), "physical Shift-click same current B2 cell", RawInputModifiers.Shift,
                () => shiftedAddressOnPress = grid.SelectedAddress);
            if (grid.SelectedAddress == "B2" && SelectedExactly("B2") && singleCopy.IsEffectivelyEnabled &&
                RangeCopy() is not { IsEffectivelyEnabled: true } && Read() == sentinel && Unchanged())
                Console.WriteLine("native XLSX Shift-click old outcome: shifted physical B2 pointer collapses to B2 instead of A1:B2");
            Require(shiftedAddressOnPress == "A1:B2" && grid.SelectedAddress == "A1:B2" && address.Text == "A1:B2" &&
                SelectedExactly("A1", "B1", "A2", "B2") && !singleCopy.IsEffectivelyEnabled &&
                grid.SelectedValue == "" && RangeCopy() is { IsEffectivelyEnabled: true } &&
                ReferenceEquals(grid.Sheet, sheet) && ReferenceEquals(sheet, vm.InspectorXlsxGridSheet) &&
                Read() == sentinel && Unchanged(),
                "native XLSX Shift-click red: real Shift pointer must extend A1 anchor to B2, not collapse or copy automatically");
            Require(window.FocusManager?.GetFocusedElement() == grid, "real Shift-click returns focus to current grid like ordinary selection");
            Press(RangeCopy()!, "explicit copy existing exact current shifted rectangle");
            WaitFor(() => Read() == expected, "explicit range copy uses exact cached TSV including blank first cell of second row");
            Require(grid.SelectedAddress == "A1:B2" && Unchanged(), "explicit copy does not change original range or workbook/session");
            Write(sentinel);

            Press(Cell("A1"), "physical Shift-click original anchor shrinks range", RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "A1" && SelectedExactly("A1") && singleCopy.IsEffectivelyEnabled &&
                RangeCopy() is not { IsEffectivelyEnabled: true } && Read() == sentinel,
                "Shift-click back to anchor collapses exactly to original cached single cell");
            Press(Cell("B2"), "physical B2 reverse anchor");
            Press(Cell("A1"), "physical Shift-click reverse rectangle", RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "B2:A1" && SelectedExactly("A1", "B1", "A2", "B2") &&
                RangeCopy() is { IsEffectivelyEnabled: true } && Read() == sentinel,
                "reverse Shift-click preserves the actual original anchor");
            Press(Cell("B1"), "physical plain click after reverse range");
            Require(grid.SelectedAddress == "B1" && SelectedExactly("B1") && singleCopy.IsEffectivelyEnabled,
                "existing plain pointer still collapses to exact visible cell");
            Press(Cell("A1"), "physical mixed Shift-Control pointer preserves existing single-cell path",
                RawInputModifiers.Shift | RawInputModifiers.Control);
            Require(grid.SelectedAddress == "A1" && SelectedExactly("A1") && singleCopy.IsEffectivelyEnabled &&
                RangeCopy() is not { IsEffectivelyEnabled: true } && Read() == sentinel,
                "native exact Shift-only extension does not broaden mixed modifier behavior");

            Press(Cell("E1"), "physical merged anchor");
            Press(Cell("F2"), "physical Shift-click range containing actual merge", RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "E1:F2" && nav.Anchor(new(1, 6)) == new XlsxGridCell(1, 5) &&
                SelectedExactly("E1", "F1", "E2", "F2") && RangeCopy() is not { IsEffectivelyEnabled: true } &&
                !singleCopy.IsEffectivelyEnabled && Read() == sentinel,
                "Shift pointer extends the visible merged rectangle without weakening existing cached copy refusal");
            Press(Cell("F2"), "physical ordinary anchor before hidden column");
            Press(Cell("H2"), "physical Shift-click visible cell past hidden column", RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "F2:H2" && !nav.IsVisibleColumn(7) &&
                SelectedExactly("F2", "H2") && RangeCopy() is not { IsEffectivelyEnabled: true } &&
                !singleCopy.IsEffectivelyEnabled && Read() == sentinel && Unchanged(),
                "hidden G stays unmounted and range copy remains refused on same cached source");
            var retired = Cell("H2");
            Back(); Open(peerName, peer);
            WaitFor(() => vm.InspectorFileLines.Any(line => line.Text == "ordinary unrelated peer note") &&
                !grid.IsEffectivelyVisible && !retired.IsAttachedToVisualTree() && grid.Sheet is null,
                "physical peer visit retires exact grid and old pointer cells");
            Back(); OpenGrid(ordinaryName, ordinary);
            Require(grid.SelectedAddress == "A1" && SelectedExactly("A1") && singleCopy.IsEffectivelyEnabled &&
                RangeCopy() is not { IsEffectivelyEnabled: true } && Read() == sentinel && Unchanged(),
                "new workbook visit begins fresh single-cell selection, no clipboard, source or draft mutation");
            Console.WriteLine("native XLSX Shift-click accepted: exact physical rectangle and reverse/shrink, explicit cached copy, mixed/plain and merge/hidden guards, peer visit resets");

            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            bool SelectedExactly(params string[] expectedCells) =>
                Cells().Where(button => button.Classes.Contains("selected")).Select(AutomationProperties.GetName)
                    .OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(expectedCells.OrderBy(name => name, StringComparer.Ordinal));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
                    "actual mounted physical worksheet cell " + label);
                return found!;
            }
            Button? RangeCopy() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == rangeName && button.IsAttachedToVisualTree() && button.IsEffectivelyVisible &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0);
            void Open(string name, string path)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local Files row mounts " + name);
                Press(row!, "physical Files row " + name);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible,
                    "actual current file matches local path");
            }
            void OpenGrid(string name, string path)
            {
                Open(name, path);
                WaitFor(() => vm.HasInspectorXlsxGrid && toggle.IsEffectivelyVisible && fileLines.IsEffectivelyVisible &&
                    !vm.IsInspectorXlsxGridVisible, "actual bounded worksheet default text offers grid");
                Press(toggle, "physical native XLSX grid toggle");
                WaitFor(() => grid.IsEffectivelyVisible && grid.Sheet is not null &&
                    ReferenceEquals(grid.Sheet, vm.InspectorXlsxGridSheet) && !fileLines.IsEffectivelyVisible &&
                    grid.SelectedAddress == "A1" && !vm.IsInspectorTextEditing && !vm.CanStartInspectorTextEdit,
                    "exact local cached native grid is current and read-only");
            }
            void Back()
            {
                Press(panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand)), "physical Files Back");
                WaitFor(() => !vm.IsFileViewerVisible && !grid.IsEffectivelyVisible,
                    "current workbook viewer retires through Files");
            }
            void Arrow(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                Require(window.FocusManager?.GetFocusedElement() is Visual focused &&
                    (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused)),
                    "actual current mounted native grid owns physical keyboard input");
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(100);
            }
            void Press(Button button, string reason, RawInputModifiers modifiers = RawInputModifiers.None, Action? onDown = null)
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
                            { point = target; return true; }
                    return false;
                }, reason);
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left, modifiers);
                onDown?.Invoke();
                window.MouseUp(point.Value, MouseButton.Left, modifiers); Pump(100);
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string text) => clipboard.SetTextAsync(text).GetAwaiter().GetResult();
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
