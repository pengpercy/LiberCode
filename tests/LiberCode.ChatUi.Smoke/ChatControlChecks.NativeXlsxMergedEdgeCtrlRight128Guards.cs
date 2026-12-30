using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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
    // Separate guard vectors for the exact cached-edge contraction.
    internal static void NativeXlsxMergedEdgeCtrlRight128Guards()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless exact keyboard fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "xlsx-frozen-merged-edge";
        const string originalDraft = "Keep the exact ordinary local draft";
        const string sentinel = "unchanged local worksheet clipboard";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("repo").FullName;
        var xlsx = Path.Combine(root, "fixture.xlsx");
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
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
                  <sheets><sheet name="Bounded frozen grid" sheetId="1" r:id="sheet"/></sheets>
                </workbook>
                """);
            Put("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="sheet" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            var rows = string.Concat(Enumerable.Range(2, 19).Select(r =>
                $"<row r=\"{r}\">" + string.Concat(Enumerable.Range(1, 5).Select(c =>
                    $"<c r=\"{(char)('A' + c - 1)}{r}\"><v>{r * 10 + c}</v></c>")) + "</row>"));
            Put("xl/worksheets/sheet1.xml", $$"""
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                  <sheetData>
                    <row r="1"><c r="A1"><v>11</v></c><c r="B1" t="inlineStr"><is><t>Merged title</t></is></c></row>
                    {{rows}}
                  </sheetData>
                  <mergeCells count="2"><mergeCell ref="B1:E1"/><mergeCell ref="B3:C3"/></mergeCells>
                </worksheet>
                """);
            void Put(string name, string content)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        var bytes = File.ReadAllBytes(xlsx);
        var peerPath = Path.Combine(root, "peer.xlsx");
        File.WriteAllBytes(peerPath, bytes);
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root);
        var thread = store.CreateThread(project, "Fixture", "Read-only bounded worksheet", Selection);
        store.WriteComposerDraft(thread.ThreadId, originalDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var record = observer.GetThread(thread.ThreadId) ?? throw new InvalidOperationException("Missing exact local fixture.");
        var source = Exact(record);
        var savedDraft = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert native process disables app and background updates before opening workbook");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
        var inspector = new RightPanelTabs();
        var chip = new InlineFileChip { File = new(Path.GetFileName(xlsx), xlsx, null, "", "DOC") };
        var peerChip = new InlineFileChip { File = new(Path.GetFileName(peerPath), peerPath, null, "", "DOC") };
        var links = new StackPanel { Children = { chip, peerChip } };
        var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
        Grid.SetColumn(inspector, 1);
        var window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(160);
            Require(vm.Providers.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                ReferenceEquals(vm.ActiveThread, vm.Threads.Single(item => item.ThreadId == thread.ThreadId)) &&
                vm.ComposerText == originalDraft && Durable(),
                "actual exact canonical local thread and independent original draft are mounted");
            Press((Button)chip.Content!, "physical already authorized local XLSX chip");
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && fileLines.IsEffectivelyVisible &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text is { } text && text.Contains("Merged title", StringComparison.Ordinal)) &&
                vm.InspectorFileText.Contains("205", StringComparison.Ordinal),
                "actual original workbook opens exact cached native text without file editing");
            var fileOwner = vm.ActiveInspectorFile!;
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            Press(toggle, "physical actual cached XLSX grid toggle");
            var grid = inspector.FindControl<InspectorXlsxGrid>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var copyCell = inspector.FindControl<Button>("InspectorXlsxCopyCell")!;
            var copyRange = inspector.FindControl<Button>("InspectorXlsxCopyRange")!;
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && grid.Sheet is not null &&
                address.Text == "A1", "the exact mounted cached grid starts at A1");
            var sheet = grid.Sheet!;
            var navigation = sheet.Navigation ?? throw new InvalidOperationException("No cached sheet navigation.");
            Require(navigation.RowCount == 20 && navigation.ColumnCount == 5 && !sheet.Truncated &&
                sheet.OdsCellTypes is null && sheet.ValueAt(new(1, 1)) == "11" &&
                sheet.ValueAt(new(1, 2)) == "Merged title" && sheet.ValueAt(new(20, 5)) == "205" &&
                navigation.Anchor(new(1, 5)) == new XlsxGridCell(1, 2) &&
                navigation.Cover(new(new(1, 2), new(1, 2))) == new XlsxGridRectangle(1, 2, 1, 5) &&
                vm.AllowInspectorXlsxRangeCopy && !vm.AllowInspectorOdsWholeSheetCopy && Owns(),
                "exact mounted complete 20x5 ordinary XLSX B1:E1 merge is the frozen cached right edge");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Press(Cell("A1"), "physical exact A1 grid anchor");
            Require(SingleA(), "the actual A1 cached value and only A1 are selected");
            Arrow(RawInputModifiers.Shift);
            Require(RangeAB(), "physical Shift+Right creates exact A1:B1 with all merged coverage selected");
            var rangeCopy = copyRange.IsEffectivelyEnabled;
            Arrow(RawInputModifiers.None);
            Require(SingleB() && NoCopy(),
                "existing ordinary Right collapses the original merged-edge range to B1 without copying");
            Press(Cell("A1"), "physical restore exact A1 before frozen Ctrl target");
            Require(SingleA(), "exact original A1 restored");
            Arrow(RawInputModifiers.Shift);
            Require(RangeAB() && copyRange.IsEffectivelyEnabled == rangeCopy && Owns() && NoCopy() && Durable(),
                "frozen physical A1 then Shift+Right reaches original exact range and owner without mutation");
            KeyChord(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
            KeyChord(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control);
            KeyChord(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Control | RawInputModifiers.Alt);
            Require(RangeAB() && Durable(), "other Ctrl directions and extra modifiers cannot exercise the narrow edge contraction");
            Press(Cell("A2"), "physical ordinary unmerged A2");
            Arrow(RawInputModifiers.Shift);
            Require(address.Text == "A2:B2" && SelectedExactly("A2", "B2") && Owns() && FocusOwned(),
                "actual adjacent ordinary range does not contain a merge");
            Arrow(RawInputModifiers.Control);
            Require(address.Text == "A2:B2" && SelectedExactly("A2", "B2") && Owns() && FocusOwned() && Durable() && NoCopy(),
                "physical Ctrl+Right does not collapse unmerged ordinary range");
            Press(Cell("A3"), "physical adjacent A3 before nonedge merge");
            Arrow(RawInputModifiers.Shift);
            Require(address.Text == "A3:B3" && SelectedExactly("A3", "B3", "C3") && Owns() && FocusOwned() &&
                navigation.Cover(new(new(3, 2), new(3, 2))) == new XlsxGridRectangle(3, 2, 3, 3),
                "actual horizontal B3:C3 merge does not touch the cached edge");
            Arrow(RawInputModifiers.Control);
            Require(address.Text == "A3:B3" && SelectedExactly("A3", "B3", "C3") && Owns() && FocusOwned() && Durable() && NoCopy(),
                "physical Ctrl+Right does not collapse an interior horizontal merge");
            Press(Cell("B1"), "physical already collapsed edge merge");
            Require(SingleB() && FocusOwned(), "actual B1:E1 already selected before refusal");
            Arrow(RawInputModifiers.Control);
            Require(SingleB() && Owns() && FocusOwned() && Durable() && NoCopy(),
                "physical Ctrl+Right does not broaden existing single-cell movement");
            Console.WriteLine("Native XLSX merged-edge Ctrl+Right guards: unmerged, nonedge, collapsed, alternative direction and extra modifier refuse.");

            ResetEdge();
            var selectionReentered = false;
            void SelectAgain(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (selectionReentered || change.Property != InspectorXlsxGrid.SelectedAddressProperty || grid.SelectedAddress != "B1") return;
                selectionReentered = true;
                window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                window.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                Require(grid.SelectedAddress == "A1", "nested actual physical left establishes fresh A1");
                window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
                window.KeyRelease(Key.Right, RawInputModifiers.Shift, PhysicalKey.ArrowRight, null);
                Require(grid.SelectedAddress == "A1:B1", "nested actual physical Shift+Right establishes fresh original range");
            }
            grid.PropertyChanged += SelectAgain;
            try { Arrow(RawInputModifiers.Control); }
            finally { grid.PropertyChanged -= SelectAgain; }
            Require(selectionReentered && RangeAB() && Durable() && NoCopy(),
                "selection ABA during address notification retains fresh original range and rejects stale value or copy publication");

            var ownerReentered = false;
            void Remount(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (ownerReentered || change.Property != InspectorXlsxGrid.SelectedAddressProperty || grid.SelectedAddress != "B1") return;
                ownerReentered = true;
                vm.ToggleInspectorXlsxGridCommand.Execute(null);
                Require(!vm.IsInspectorXlsxGridVisible && grid.Sheet is null, "actual text mode retires current mounted sheet");
                vm.ToggleInspectorXlsxGridCommand.Execute(null);
                Require(vm.IsInspectorXlsxGridVisible && ReferenceEquals(grid.Sheet, sheet) &&
                    grid.SelectedAddress == "A1" && toggle.Focus(), "actual same cached sheet remount establishes new A1 and toggle focus");
            }
            grid.PropertyChanged += Remount;
            try { Arrow(RawInputModifiers.Control); }
            finally { grid.PropertyChanged -= Remount; }
            Require(ownerReentered && Owns() && toggle.IsFocused && address.Text == "A1" && value.Text == "11" &&
                copyCell.IsEffectivelyEnabled && SelectedExactly("A1") && Durable() && NoCopy(),
                "same-sheet grid/text owner ABA during address notification preserves newly mounted A1, value and focus");

            ResetEdge();
            var focusMoved = false;
            void MoveFocus(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (focusMoved || change.Property != InspectorXlsxGrid.SelectedAddressProperty || grid.SelectedAddress != "B1") return;
                focusMoved = true;
                Require(toggle.Focus(), "ordinary exact window focus changes during committed passive selection publication");
            }
            grid.PropertyChanged += MoveFocus;
            try { Arrow(RawInputModifiers.Control); }
            finally { grid.PropertyChanged -= MoveFocus; }
            Require(focusMoved && toggle.IsFocused && Owns() && SingleB() && Durable() && NoCopy(),
                "focus-only drift keeps completed passive selection display without focus theft or clipboard action");

            ResetEdge();
            Arrow(RawInputModifiers.Control);
            Require(SingleB() && Owns() && FocusOwned() && Durable() && NoCopy(),
                "fresh physical exact edge contraction remains functional after all narrow refusals");
            Press((Button)peerChip.Content!, "physical distinct authorized peer workbook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peerPath && vm.HasInspectorXlsxGrid,
                "actual complete cached peer workbook opens through existing native file chip");
            if (!vm.IsInspectorXlsxGridVisible) Press(toggle, "physical current peer grid toggle");
            WaitFor(() => grid.Sheet is not null && !ReferenceEquals(grid.Sheet, sheet) &&
                grid.IsEffectivelyVisible && address.Text == "A1" && value.Text == "11",
                "peer workbook remount has its independent current A1");
            var peerSheet = grid.Sheet;
            var peerOwner = vm.ActiveInspectorFile;
            Require(!ReferenceEquals(peerOwner, fileOwner) && !ReferenceEquals(peerSheet, sheet),
                "exact peer file and cached sheet owner are independently current");
            Press(Cell("A1"), "physical peer current A1");
            Arrow(RawInputModifiers.Control);
            Require(ReferenceEquals(grid.Sheet, peerSheet) && ReferenceEquals(vm.ActiveInspectorFile, peerOwner) &&
                address.Text == "A1" && value.Text == "11" && SelectedExactly("A1") &&
                FocusOwned() && NoCopy() && Durable(),
                "fresh peer workbook cannot inherit prior exact edge contraction or selection");
            Console.WriteLine("Native XLSX merged-edge Ctrl+Right reentry: exact selection ABA, same cached owner remount, focus-only drift, fresh physical recovery and distinct peer owner preserve current durable source and clipboard.");

            void ResetEdge()
            {
                Press(Cell("A1"), "physical reset exact A1 for current edge guard");
                Require(SingleA(), "fresh current A1");
                Arrow(RawInputModifiers.Shift);
                Require(RangeAB(), "fresh current edge range");
            }
            void KeyChord(Key key, PhysicalKey physical, RawInputModifiers mods)
            {
                Require(FocusOwned(), "exact mounted grid owns other physical keyboard chord");
                window.KeyPress(key, mods, physical, null);
                window.KeyRelease(key, mods, physical, null);
                Pump(100);
            }

            bool Owns() => window.IsActive && ReferenceEquals(inspector.DataContext, vm) &&
                ReferenceEquals(vm.ActiveThread, vm.Threads.Single(item => item.ThreadId == thread.ThreadId)) &&
                ReferenceEquals(vm.ActiveInspectorFile, fileOwner) && vm.ActiveInspectorFile?.FullPath == xlsx &&
                ReferenceEquals(grid.Sheet, sheet) && ReferenceEquals(vm.InspectorXlsxGridSheet, sheet) &&
                grid.IsEffectivelyVisible && grid.IsEffectivelyEnabled && !fileLines.IsEffectivelyVisible &&
                vm.IsInspectorXlsxGridVisible && !vm.IsInspectorTextEditing && !vm.CanStartInspectorTextEdit &&
                vm.AllowInspectorXlsxRangeCopy && !vm.AllowInspectorOdsWholeSheetCopy && vm.Providers.Count == 0;
            bool FocusOwned() => window.FocusManager?.GetFocusedElement() is Visual focused &&
                (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused));
            bool NoCopy() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel;
            bool SingleA() => address.Text == "A1" && value.Text == "11" && copyCell.IsEffectivelyEnabled &&
                SelectedExactly("A1") && Owns() && FocusOwned() && NoCopy();
            bool RangeAB() => address.Text == "A1:B1" && value.Text == "" && !copyCell.IsEffectivelyEnabled &&
                SelectedExactly("A1", "B1", "C1", "D1", "E1") && Owns() && FocusOwned() && NoCopy();
            bool SingleB() => address.Text == "B1" && value.Text == "Merged title" && copyCell.IsEffectivelyEnabled &&
                !copyRange.IsEffectivelyEnabled && SelectedExactly("B1", "C1", "D1", "E1");
            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            bool SelectedExactly(params string[] expected) => Cells().Where(button => button.Classes.Contains("selected"))
                .Select(AutomationProperties.GetName).OrderBy(name => name, StringComparer.Ordinal)
                .SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
                    "actual mounted cached cell " + label);
                return found!;
            }
            void Arrow(RawInputModifiers mods)
            {
                Require(FocusOwned(), "exact mounted grid owns actual keyboard focus");
                window.KeyPress(Key.Right, mods, PhysicalKey.ArrowRight, null);
                window.KeyRelease(Key.Right, mods, PhysicalKey.ArrowRight, null);
                Pump(100);
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView();
                Point? hit = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || button.Bounds.Width <= 0 ||
                        button.Bounds.Height <= 0 || button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is not { } point ||
                        window.InputHitTest(point) is not Visual visual ||
                        !(ReferenceEquals(button, visual) || button.IsVisualAncestorOf(visual))) return false;
                    hit = point; return true;
                }, reason);
                window.MouseMove(hit!.Value); window.MouseDown(hit.Value, MouseButton.Left); window.MouseUp(hit.Value, MouseButton.Left);
                Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static string Exact(ThreadRecord thread) => JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
        bool Durable() => File.ReadAllBytes(xlsx).SequenceEqual(bytes) && File.ReadAllBytes(peerPath).SequenceEqual(bytes) &&
            Directory.GetFileSystemEntries(root).OrderBy(path => path, StringComparer.Ordinal).SequenceEqual(new[] { xlsx, peerPath }.OrderBy(path => path, StringComparer.Ordinal)) &&
            observer.GetThread(thread.ThreadId) is { } current && Exact(current) == source &&
            observer.ReadComposerDraftWriteGuard(thread.ThreadId) == savedDraft && observer.ReadComposerQueue().Count == 0 &&
            observer.ListThreads().Count == 1 && vm.ComposerText == originalDraft;
    }
}
