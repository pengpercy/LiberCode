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
    // Product-quality native UI only: frozen Spreadsheet.tsx:701-728 exposes
    // copy of a selected range. This proves only ordinary cached visible
    // unmerged local XLSX rectangles, never formula evaluation or browser parity.
    internal static void NativeXlsxCachedRangeCopy(bool keyboard = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "xlsx-cached-range-copy", draft = "Keep original unsent draft.";
        const string ordinaryName = "ordinary.xlsx", budgetName = "budget.xlsx", peerName = "notes.txt";
        const string sentinel = "Clipboard belongs to the isolated range fixture.";
        const string rangeName = "InspectorXlsxCopyRange";
        const string expected = "Alpha\t42\n\tBeta";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var ordinary = Path.Combine(checkout.FullName, ordinaryName);
        var budget = Path.Combine(checkout.FullName, budgetName);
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
        // Complete 3x20 source (60 actual cached cells, each below the
        // decoder's existing per-cell limit) exceeds the narrow 64KiB TSV
        // range budget without any truncated or synthetic grid state.
        var large = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var row = 1; row <= 3; row++)
        {
            large.Append("<row r=\"").Append(row).Append("\">");
            for (var column = 0; column < 20; column++)
            {
                var cell = (char)('A' + column);
                large.Append("<c r=\"").Append(cell).Append(row)
                    .Append("\" t=\"inlineStr\"><is><t>").Append(new string('x', 1200))
                    .Append("</t></is></c>");
            }
            large.Append("</row>");
        }
        large.Append("</sheetData></worksheet>");
        WriteWorkbook(budget, large.ToString());
        File.WriteAllText(peer, "ordinary unrelated peer note\n");
        var originals = new[] { ordinary, budget, peer }.ToDictionary(path => path, File.ReadAllBytes);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Cached worksheet range copy", Selection);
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
            if (keyboard)
            {
                WaitFor(() => panel.IsAttachedToVisualTree() && panel.IsEffectivelyVisible &&
                    ReferenceEquals(panel.DataContext, vm) && ReferenceEquals(window.Content, panel) &&
                    ReferenceEquals(TopLevel.GetTopLevel(panel), window) && panel.Bounds.Width > 0 &&
                    vm.IsFilesTab && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "actual original direct Files panel is mounted with its exact owner");
                Console.WriteLine($"native XLSX range key panel preflight: direct mounted Files owner, bounds={panel.Bounds}, filesTab={vm.IsFilesTab}");
            }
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
            Console.WriteLine("native XLSX range copy preflight: exact complete local cached unmerged visible A1:B2 selected physically, Alpha/42/blank/Beta, existing single action disabled, clipboard sentinel and originals unchanged");
            if (RangeCopy() is not { IsEffectivelyEnabled: true })
                throw new InvalidOperationException("native XLSX range copy red: mounted ordinary cached rectangle has no enabled range copy action");

            var copy = RangeCopy()!;
            Press(copy, "physical ordinary cached rectangle copy");
            WaitFor(() => Read() == expected, "actual clipboard contains exact TSV rectangle including blank first cell of second row");
            Require(grid.SelectedAddress == "A1:B2" && SelectedExactly("A1", "B1", "A2", "B2") &&
                Unchanged(), "clipboard handoff leaves selected geometry, workbook, draft and session unchanged");

            if (keyboard)
            {
                // The physical positive click above must have placed focus on
                // the existing explicit action, not on its sibling grid.
                Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), copy) && copy.IsFocused &&
                    ReferenceEquals(RangeCopy(), copy) && grid.SelectedAddress == "A1:B2",
                    "actual explicit button outside the grid owns physical input while ordinary range remains selected");
                Write(sentinel);
                CopyKey(RawInputModifiers.Control);
                Require(Read() == sentinel && Unchanged(), "primary+C outside the current worksheet has no cached range copy authority");
                Press(Cell("A1"), "physical new keyboard-copy A1 anchor");
                Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
                Arrow(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Require(grid.SelectedAddress == "A1:B2" && RangeCopy() is { IsEffectivelyEnabled: true } &&
                    SelectedExactly("A1", "B1", "A2", "B2") && ReferenceEquals(grid.Sheet, sheet) &&
                    Read() == sentinel && Unchanged(), "actual current keyboard range re-established after successful existing explicit clipboard action");
                CopyKey(RawInputModifiers.Control | RawInputModifiers.Shift);
                CopyKey(RawInputModifiers.Control | RawInputModifiers.Alt);
                Require(Read() == sentinel && grid.SelectedAddress == "A1:B2" && Unchanged(),
                    "mixed modifiers do not invoke native cached range copy");
                var focused = window.FocusManager?.GetFocusedElement();
                Require(focused is Visual focusVisual && (ReferenceEquals(focusVisual, grid) ||
                    grid.IsVisualAncestorOf(focusVisual)), "actual current grid still owns physical keyboard focus before primary+C");
                Console.WriteLine("native XLSX range key preflight: exact current physically focused A1:B2, existing explicit TSV success, unrelated and mixed modifiers untouched");
                CopyKey(RawInputModifiers.Control);
                if (Read() == sentinel && ReferenceEquals(window.FocusManager?.GetFocusedElement(), focused) &&
                    grid.SelectedAddress == "A1:B2" && SelectedExactly("A1", "B1", "A2", "B2") &&
                    RangeCopy() is { IsEffectivelyEnabled: true } && Unchanged())
                    Console.WriteLine("native XLSX range key old outcome: real primary+C leaves clipboard sentinel despite available exact cached TSV action");
                Require(Read() == expected && ReferenceEquals(window.FocusManager?.GetFocusedElement(), focused) &&
                    grid.SelectedAddress == "A1:B2" && SelectedExactly("A1", "B1", "A2", "B2") && Unchanged(),
                    "native XLSX range key red: actual grid-focused primary+C copies exactly the admitted cached TSV without focus or selection change");
            }

            // Cardinality is not sufficient: separator/control characters,
            // covered merges and hidden spans must not become rich ranges.
            Refuse("C1", Key.Right, PhysicalKey.ArrowRight, "C1:D1", "embedded\ttab");
            Refuse("C2", Key.Right, PhysicalKey.ArrowRight, "C2:D2", "embedded\nnewline");
            Refuse("C3", Key.Right, PhysicalKey.ArrowRight, "C3:D3", "embedded\u007fcontrol");
            Require(nav.Anchor(new(1, 6)) == new XlsxGridCell(1, 5), "actual E1:F1 merge is present in same native decoded sheet");
            Refuse("E1", Key.Down, PhysicalKey.ArrowDown, "E1:E2", "Merged heading");
            Require(!nav.IsVisibleColumn(7) && !Cells().Any(b => AutomationProperties.GetName(b) == "G2"),
                "actual hidden G column not mounted");
            Refuse("F2", Key.Right, PhysicalKey.ArrowRight, "F2:H2", "62");
            Require(!nav.IsVisibleRow(4) && !Cells().Any(b => AutomationProperties.GetName(b) == "A4"),
                "actual hidden row 4 not mounted");
            Refuse("A3", Key.Down, PhysicalKey.ArrowDown, "A3:A5", "13");

            Back(); OpenGrid(budgetName, budget);
            var big = grid.Sheet!;
            Require(!ReferenceEquals(big, sheet) && !big.Truncated && big.Navigation is { RowCount: 3, ColumnCount: 20 } &&
                big.Rows.Sum(row => row.Sum(cell => cell.Length)) == 72000,
                "actual distinct complete decoded 3x20 worksheet exceeds narrow text budget");
            Write(sentinel);
            Press(Cell("A1"), "physical first budget cell");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Shift);
            Arrow(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control | RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "A1:T3" && !singleCopy.IsEffectivelyEnabled &&
                RangeCopy() is not { IsEffectivelyEnabled: true } && Read() == sentinel && Unchanged(),
                "actual physical cached-edge rectangle over 64KiB cannot write clipboard");

            if (keyboard)
            {
                CopyKey(RawInputModifiers.Control);
                Require(Read() == sentinel && grid.SelectedAddress == "A1:T3" && Unchanged(),
                    "physical primary+C refuses an existing over-budget cached rectangle");
            }

            Back(); OpenGrid(ordinaryName, ordinary);
            Require(grid.SelectedAddress == "A1" && singleCopy.IsEffectivelyEnabled &&
                RangeCopy() is not { IsEffectivelyEnabled: true }, "new ordinary workbook visit resets range to current single cell");
            Write(sentinel);
            if (keyboard)
            {
                Press(Cell("A1"), "physical exact current complete XLSX single-cell keyboard boundary");
                CopyKey(RawInputModifiers.Control);
                Require(Read() == "Alpha" && grid.SelectedAddress == "A1" && Unchanged(),
                    "actual complete XLSX single-cell shortcut copies only its admitted cached value");
                // Re-establish a distinct sentinel so the existing explicit
                // button must still perform its own real clipboard write.
                Write(sentinel);
            }
            Press(singleCopy, "existing native cached single-cell copy after range visit");
            WaitFor(() => Read() == "Alpha", "existing single-cell copy remains exact");
            Press(Cell("A1"), "physical new ordinary A1 anchor");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Arrow(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            var retired = RangeCopy() ?? throw new InvalidOperationException("Missing usable range action on new visit.");
            Require(retired.IsEffectivelyEnabled && grid.SelectedAddress == "A1:B2", "actual new ordinary rectangle owns usable action");
            Write(sentinel);
            Back(); Open(peerName, peer);
            WaitFor(() => vm.InspectorFileLines.Any(line => line.Text == "ordinary unrelated peer note") &&
                !grid.IsEffectivelyVisible && !retired.IsEffectivelyVisible && grid.Sheet is null,
                "physical text peer retires workbook/grid/range action");
            retired.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            Require(Read() == sentinel && Unchanged(),
                "late event from retired hidden rectangle control cannot write clipboard or mutate originals/session");
            if (keyboard)
            {
                FindTextBlock? row = null;
                Point? hitPoint = null;
                WaitFor(() =>
                {
                    row = fileLines.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                        text.IsEffectivelyVisible && text.IsSourceLine && text.Text == "ordinary unrelated peer note");
                    if (row is null || !row.IsEffectivelyEnabled) return false;
                    var rect = row.TextLayout.HitTestTextRange(0, 1).FirstOrDefault();
                    if (rect.Width <= 0 || rect.Height <= 0 ||
                        row.TranslatePoint(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), window) is not { } point ||
                        window.InputHitTest(point) is not Visual hit || !(ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit))) return false;
                    hitPoint = point;
                    return true;
                }, "actual current text peer glyph owns nonmutating physical pointer input");
                window.MouseMove(hitPoint!.Value);
                window.MouseDown(hitPoint.Value, MouseButton.Left);
                window.MouseUp(hitPoint.Value, MouseButton.Left);
                Pump(100);
                Require(row!.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), row) &&
                    string.IsNullOrEmpty(row.SelectedText) && Read() == sentinel,
                    "actual peer source owns physical focus without selected text or clipboard change");
                CopyKey(RawInputModifiers.Control);
                Require(Read() == sentinel && grid.Sheet is null && Unchanged(),
                    "actual primary+C after peer retirement cannot copy old workbook bytes");
                Console.WriteLine("native XLSX range key accepted: actual focused primary+C exact cached TSV, mixed and outside input unchanged, invalid and retired ranges refused");
            }
            Console.WriteLine("native XLSX range copy accepted: physical exact 2x2 TSV including blank, delimiter/control/merge/hidden/budget refusal, single-cell and stale peer guards, all originals unchanged");

            void Refuse(string start, Key key, PhysicalKey physical, string range, string cached)
            {
                Write(sentinel);
                Press(Cell(start), "physical boundary cell " + start);
                Require(grid.SelectedAddress == start && grid.SelectedValue == cached &&
                    singleCopy.IsEffectivelyEnabled && Read() == sentinel, "actual cached boundary cell is selected before range");
                Arrow(key, physical, RawInputModifiers.Shift);
                Require(grid.SelectedAddress == range && !singleCopy.IsEffectivelyEnabled &&
                    RangeCopy() is not { IsEffectivelyEnabled: true } && Read() == sentinel && Unchanged(),
                    "physical boundary range " + range + " refuses cached TSV copy");
                if (keyboard)
                {
                    CopyKey(RawInputModifiers.Control);
                    Require(Read() == sentinel && grid.SelectedAddress == range && Unchanged(),
                        "actual primary+C refuses existing inadmissible cached range " + range);
                }
            }
            void CopyKey(RawInputModifiers modifiers)
            {
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
                Pump(100);
            }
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
                            { point = target; return true; }
                    return false;
                }, reason);
                window.MouseMove(point!.Value); window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left); Pump(100);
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
