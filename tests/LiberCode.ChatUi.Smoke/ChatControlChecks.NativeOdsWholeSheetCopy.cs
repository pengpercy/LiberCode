using System.IO.Compression;
using System.Reflection;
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
using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen OfficeViewer.tsx supplies only the current ODS worksheet's copy
    // text to VirtualTablePreview's select-all/copy route. Native bounded local
    // ordinary cached sheet only, not worker or full browser parity.
    internal static void NativeOdsWholeSheetCopy()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "ods-whole-sheet-copy", draft = "Independent unsent conversation draft.";
        const string sentinel = "Original isolated clipboard", ordinary = "ordinary.ods", peerName = "peer.ts";
        const string firstText = "Alpha\t\t42\nBeta\tGamma\t1", secondText = "Widgets\t7\nCables\t91";
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1", "isolated Linux fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var ods = Path.Combine(checkout.FullName, ordinary);
        var peer = Path.Combine(checkout.FullName, peerName);
        File.WriteAllText(peer, "const unrelated = 7;\n");
        using (var archive = new ZipArchive(File.Create(ods), ZipArchiveMode.Create))
        {
            Put("mimetype", "application/vnd.oasis.opendocument.spreadsheet", CompressionLevel.NoCompression);
            // Frozen scripts/scenarios/ods-select-all-copies-offscreen-cells.e2e.ts:
            // 150 rows, signed numeric display and signed text kept distinct.
            var shipmentRows = string.Concat(Enumerable.Range(1, 150).Select(index => index switch
            {
                148 => "<table:table-row><table:table-cell office:value-type=\"float\" office:value=\"-12.50\"><text:p>-12.50</text:p></table:table-cell></table:table-row>",
                149 => "<table:table-row><table:table-cell office:value-type=\"string\"><text:p>+3</text:p></table:table-cell></table:table-row>",
                _ => $"<table:table-row><table:table-cell office:value-type=\"string\"><text:p>{(index == 150 ? "Final shipment" : $"Shipment {index}")}</text:p></table:table-cell></table:table-row>"
            }));
            Put("content.xml", $$"""
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                    xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                    xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                  <office:body><office:spreadsheet>
                    <table:table table:name="Budget">
                      <table:table-row><table:table-cell office:value-type="string"><text:p>Alpha</text:p></table:table-cell><table:table-cell/><table:table-cell office:value-type="float" office:value="42"/></table:table-row>
                      <table:table-row><table:table-cell office:value-type="string"><text:p>Beta</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Gamma</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="1"/></table:table-row>
                    </table:table>
                    <table:table table:name="Inventory">
                      <table:table-row><table:table-cell office:value-type="string"><text:p>Widgets</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="7"/></table:table-row>
                      <table:table-row><table:table-cell office:value-type="string"><text:p>Cables</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="91"/></table:table-row>
                    </table:table>
                    <table:table table:name="Delimiter">
                      <table:table-row><table:table-cell office:value-type="string"><text:p>embedded<text:tab/>tab</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>Tail</text:p></table:table-cell></table:table-row>
                    </table:table>
                    <table:table table:name="Oversized">
                      <table:table-row table:number-rows-repeated="41"><table:table-cell table:number-columns-repeated="25" office:value-type="string"><text:p>large</text:p></table:table-cell></table:table-row>
                    </table:table>
                    <table:table table:name="Merged">
                      <table:table-row><table:table-cell table:number-columns-spanned="2" table:number-rows-spanned="1" office:value-type="string"><text:p>Title</text:p></table:table-cell><table:covered-table-cell/><table:table-cell office:value-type="string"><text:p>Tail</text:p></table:table-cell></table:table-row>
                    </table:table>
                    <table:table table:name="VerticalRect">
                      <table:table-row><table:table-cell table:number-columns-spanned="2" table:number-rows-spanned="2" office:value-type="string"><text:p>Rectangle</text:p></table:table-cell><table:covered-table-cell/><table:table-cell office:value-type="string"><text:p>Right</text:p></table:table-cell></table:table-row>
                      <table:table-row><table:covered-table-cell/><table:covered-table-cell/><table:table-cell office:value-type="string"><text:p>Lower</text:p></table:table-cell></table:table-row>
                    </table:table>
                    <table:table table:name="Shipments">
                      {{shipmentRows}}
                    </table:table>
                    <table:table table:name="Ambiguous">
                      <table:table-row><table:table-cell office:value-type="string"><text:p>Safe</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>=SUM(1,2)</text:p></table:table-cell></table:table-row>
                    </table:table>
                  </office:spreadsheet></office:body>
                </office:document-content>
                """);
            void Put(string name, string contents, CompressionLevel level = CompressionLevel.Optimal)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name, level).Open());
                writer.Write(contents);
            }
        }
        var odsBytes = File.ReadAllBytes(ods); var peerBytes = File.ReadAllBytes(peer);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "ODS whole sheet", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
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
            var single = panel.FindControl<Button>("InspectorXlsxCopyCell")!;
            var oldRange = panel.FindControl<Button>("InspectorXlsxCopyRange")!;
            var toggle = panel.FindControl<Button>("InspectorXlsxGridToggle")!;
            var picker = panel.FindControl<ComboBox>("InspectorXlsxSheetChoice")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            vm.SelectInspectorTabCommand.Execute("Files");
            Write(sentinel);
            Open(ordinary, ods);
            WaitFor(() => vm.HasInspectorXlsxGrid && toggle.IsEffectivelyVisible && fileLines.IsEffectivelyVisible &&
                vm.InspectorFileText.Contains("Inventory", StringComparison.Ordinal), "actual complete local ODS cached text and grid affordance");
            var originalText = vm.InspectorFileText;
            Press(toggle, "physical ODS grid toggle");
            WaitFor(() => grid.IsEffectivelyVisible && grid.Sheet is { Truncated: false } &&
                ReferenceEquals(grid.Sheet, vm.InspectorXlsxGridSheet) && SheetLabel(picker.SelectedItem) == "Budget" &&
                picker.Items.Cast<object>().Select(SheetLabel).SequenceEqual(["Budget", "Inventory", "Delimiter", "Oversized", "Merged", "VerticalRect", "Shipments", "Ambiguous"]) &&
                !fileLines.IsEffectivelyVisible && !vm.IsInspectorTextEditing && !vm.CanStartInspectorTextEdit,
                "actual complete ordinary ODS worksheet and all cached sheet choices are mounted");
            var first = grid.Sheet!;
            Require(first.Navigation is { RowCount: 2, ColumnCount: 3 } && first.ValueAt(new(1, 1)) == "Alpha" &&
                first.ValueAt(new(1, 2)) == "" && first.ValueAt(new(1, 3)) == "42" &&
                first.ValueAt(new(2, 1)) == "Beta" && first.ValueAt(new(2, 2)) == "Gamma" && first.ValueAt(new(2, 3)) == "1" &&
                !vm.AllowInspectorXlsxRangeCopy && !oldRange.IsEffectivelyVisible && Original(), "exact cached first worksheet values, including blank");
            Press(Cell("B2"), "physical existing ODS single cell");
            Require(grid.SelectedAddress == "B2" && grid.SelectedValue == "Gamma" && single.IsEffectivelyEnabled,
                "actual existing ODS single-cell copy active");
            Press(single, "physical existing ODS single-cell copy");
            WaitFor(() => Read() == "Gamma", "existing cached single-cell clipboard exact");
            Write(sentinel);
            Press(Cell("A1"), "physical actual ODS A1 focus");
            Require(FocusedGrid() && grid.SelectedAddress == "A1" && SelectedExactly("A1") &&
                single.IsEffectivelyEnabled && Read() == sentinel && Original(), "exact physical first-sheet preflight and sentinel");
            Console.WriteLine("native ODS whole worksheet preflight: complete ordinary mounted two-sheet cached grid, exact physical focus, existing single-cell copy and originals unchanged");
            Chord(Key.A, PhysicalKey.A); Chord(Key.C, PhysicalKey.C);
            if (grid.SelectedAddress == "A1" && SelectedExactly("A1") && Read() == sentinel &&
                WholeCopy() is null && ReferenceEquals(grid.Sheet, first) && Original())
                Console.WriteLine("native ODS whole sheet old outcome: real primary+A/C retains single cached cell and clipboard sentinel");
            Require(grid.SelectedAddress == "A1:C2" && SelectedExactly("A1", "B1", "C1", "A2", "B2", "C2") &&
                Read() == firstText && FocusedGrid() && ReferenceEquals(grid.Sheet, first) && !single.IsEffectivelyEnabled &&
                !oldRange.IsEffectivelyVisible && WholeCopy() is { IsEffectivelyEnabled: true } && Original(),
                "native ODS whole sheet red: actual primary+A/C selects entirety and copies exact current cached worksheet TSV");

            var wholeButton = WholeCopy()!;
            Write(sentinel); Press(wholeButton, "physical existing receipt explicit whole sheet copy");
            WaitFor(() => Read() == firstText, "explicit whole-sheet button retains exact cached TSV");
            Require(wholeButton.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), wholeButton),
                "actual outside-grid explicit copy button owns focus");
            Write(sentinel); Chord(Key.C, PhysicalKey.C);
            Require(Read() == sentinel && grid.SelectedAddress == "A1:C2" && Original(), "primary+C outside the grid cannot copy even an armed whole selection");
            Press(Cell("A1"), "physical ordinary unselect retires whole receipt");
            GridKey(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            GridKey(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            GridKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
            Require(grid.SelectedAddress == "A1:C2" && SelectedExactly("A1", "B1", "C1", "A2", "B2", "C2") && WholeCopy() is null,
                "same manually selected rectangle does not grant ODS whole-sheet clipboard authority");
            Chord(Key.C, PhysicalKey.C);
            Require(Read() == sentinel && Original(), "manual rectangle cannot copy cached ODS worksheet");
            Chord(Key.A, PhysicalKey.A); Chord(Key.C, PhysicalKey.C);
            Require(Read() == firstText && WholeCopy() is { IsEffectivelyEnabled: true }, "fresh primary+A restores same current exact receipt");
            Write(sentinel);
            // Hold the clipboard observer's actual synchronous Starting event
            // and deliver two real current worksheet choices before handoff.
            // The physical Ctrl+C must not authorize a retired A->B->A receipt.
            var writesType = typeof(InspectorXlsxGrid).Assembly.GetType("LiberCode.Controls.WindowClipboardWrites")!;
            var writes = (ClipboardWriteObserver)writesType.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, [window])!;
            var budgetChoice = picker.SelectedItem!;
            var inventoryChoice = picker.Items.Cast<object>().Single(choice => SheetLabel(choice) == "Inventory");
            var reentered = false;
            void Reenter()
            {
                vm.SelectedInspectorWorkbookSheet = inventoryChoice;
                var changed = ReferenceEquals(vm.SelectedInspectorWorkbookSheet, inventoryChoice);
                vm.SelectedInspectorWorkbookSheet = budgetChoice;
                reentered = changed && ReferenceEquals(vm.SelectedInspectorWorkbookSheet, budgetChoice);
            }
            writes.Starting += Reenter;
            try { Chord(Key.C, PhysicalKey.C); }
            finally { writes.Starting -= Reenter; }
            Require(reentered && ReferenceEquals(grid.Sheet, first) && Read() == sentinel && Original(),
                "synchronous clipboard Starting A-to-B-to-A cannot replay the retired equal-sheet receipt");
            Press(Cell("A1"), "physical fresh current A1 after reentrant sheet switch");
            Chord(Key.A, PhysicalKey.A); Chord(Key.C, PhysicalKey.C);
            Require(Read() == firstText && WholeCopy() is { IsEffectivelyEnabled: true }, "fresh deliberate whole selection still copies after stale receipt refusal");
            Write(sentinel);
            // Real physical primary+A retires the armed whole receipt. A
            // synchronous existing Avalonia property observer selects the
            // second sheet and focuses its visible toggle before returning.
            var retiredDuringSelection = false;
            void SwitchOnRetired(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (retiredDuringSelection || change.Property.Name != "CanCopyWholeSheet" ||
                    grid.GetType().GetProperty("CanCopyWholeSheet")?.GetValue(grid) is not false) return;
                retiredDuringSelection = true;
                vm.SelectedInspectorWorkbookSheet = inventoryChoice;
                Require(toggle.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), toggle),
                    "actual new owner focus inside synchronous receipt retirement");
            }
            grid.PropertyChanged += SwitchOnRetired;
            try { Chord(Key.A, PhysicalKey.A); }
            finally { grid.PropertyChanged -= SwitchOnRetired; }
            Require(retiredDuringSelection && SheetLabel(picker.SelectedItem) == "Inventory" &&
                !ReferenceEquals(grid.Sheet, first) && grid.SelectedAddress == "A1" && grid.SelectedValue == "Widgets" &&
                SelectedExactly("A1") && WholeCopy() is null && toggle.IsFocused && Read() == sentinel && Original(),
                "retiring old whole selection cannot overwrite new sheet selection or steal current focus");
            Chord(Key.C, PhysicalKey.C);
            Require(Read() == sentinel, "retired whole selection cannot copy after focus switches");

            PickSheet("Budget");
            Press(Cell("A1"), "physical fresh A1 before selected-address observer");
            var changedDuringSelection = false;
            void SwitchOnAddress(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (changedDuringSelection || change.Property != InspectorXlsxGrid.SelectedAddressProperty ||
                    grid.SelectedAddress != "A1:C2" || !ReferenceEquals(grid.Sheet, first)) return;
                changedDuringSelection = true;
                vm.SelectedInspectorWorkbookSheet = inventoryChoice;
                Require(toggle.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), toggle),
                    "actual new owner focus inside synchronous selected-address publication");
            }
            grid.PropertyChanged += SwitchOnAddress;
            try { Chord(Key.A, PhysicalKey.A); }
            finally { grid.PropertyChanged -= SwitchOnAddress; }
            Require(changedDuringSelection && SheetLabel(picker.SelectedItem) == "Inventory" &&
                !ReferenceEquals(grid.Sheet, first) && grid.SelectedAddress == "A1" && grid.SelectedValue == "Widgets" &&
                SelectedExactly("A1") && WholeCopy() is null && toggle.IsFocused && Read() == sentinel && Original(),
                "whole selection publication cannot overwrite reentrant sheet or focus");
            Chord(Key.C, PhysicalKey.C);
            Require(Read() == sentinel, "retired address publication cannot copy");
            Console.WriteLine("native ODS whole-sheet synchronous selection refusal: receipt retirement and selected-address observers retain new worksheet A1, focus and clipboard");

            PickSheet("Budget");
            Press(Cell("A1"), "physical current budget after both selection reentries");
            Chord(Key.A, PhysicalKey.A); Chord(Key.C, PhysicalKey.C);
            Require(Read() == firstText && WholeCopy() is { IsEffectivelyEnabled: true } && Original(),
                "fresh deliberate whole copy works after both selection reentries");
            Write(sentinel);
            PickSheet("Inventory");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Inventory" && grid.Sheet is { } sheet && !ReferenceEquals(sheet, first) &&
                grid.SelectedAddress == "A1" && grid.SelectedValue == "Widgets" && WholeCopy() is null,
                "physical second worksheet selection retires old receipt and resets current grid");
            wholeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
            Require(Read() == sentinel && Original(), "old button without current receipt cannot copy previous sheet");
            Press(Cell("B2"), "physical second cached worksheet focus");
            Chord(Key.C, PhysicalKey.C);
            Require(Read() == sentinel && grid.SelectedAddress == "B2", "ordinary single-cell primary+C unchanged before whole selection");
            Chord(Key.A, PhysicalKey.A); Chord(Key.C, PhysicalKey.C);
            Require(grid.SelectedAddress == "A1:B2" && SelectedExactly("A1", "B1", "A2", "B2") && Read() == secondText && Original(),
                "actual second worksheet primary+A/C copies only its exact current values");
            Write(sentinel);

            Refuse("Delimiter", "embedded\ttab", 1, 2);
            Refuse("Oversized", "large", 41, 25);
            Require(CachedKind(grid.Sheet!, new(41, 25)) == "ExplicitText" &&
                CachedKind(grid.Sheet!, new(41, 26)) == "Unknown", "actual repeated cell/row metadata matches accepted cache extent");
            Refuse("Merged", "Title", 1, 3);
            Require(CachedKind(grid.Sheet!, new(1, 2)) == "Unknown", "actual covered cell never acquires explicit numeric/text type");
            Refuse("VerticalRect", "Rectangle", 2, 3);
            Require(grid.Sheet is { Navigation: { } rectangleNav } rectangleSheet &&
                CachedKind(rectangleSheet, new(2, 2)) == "Unknown" &&
                rectangleNav.Anchor(new(2, 2)) == new XlsxGridCell(1, 1) &&
                rectangleSheet.ValueAt(new(1, 3)) == "Right" && rectangleSheet.ValueAt(new(2, 3)) == "Lower" &&
                SelectedExactly("A1", "B1", "A2", "B2") && single.IsEffectivelyEnabled,
                "actual admitted 2D ODS merge selects all four explicit coordinates but never arms whole-copy");
            Press(Cell("B2"), "physical covered 2D cell resolves original anchor");
            Require(grid.SelectedAddress == "A1" && grid.SelectedValue == "Rectangle" && single.IsEffectivelyEnabled &&
                SelectedExactly("A1", "B1", "A2", "B2") && Read() == sentinel,
                "physical covered cell remains the existing single-cell selection");
            Press(single, "physical existing copy of 2D merge anchor");
            WaitFor(() => Read() == "Rectangle", "existing single-cell copy of 2D merge anchor remains exact");
            Write(sentinel);
            Console.WriteLine("native ODS whole-sheet rectangle refusal: admitted 2D cached grid, primary+A/C refused, physical covered-cell single-copy retained");
            PickSheet("Shipments");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Shipments" && grid.Sheet is { Truncated: false, Navigation: { RowCount: 150, ColumnCount: 1 } } &&
                grid.SelectedAddress == "A1" && grid.SelectedValue == "Shipment 1" && Cells().Any(button => AutomationProperties.GetName(button) == "A1") &&
                !Cells().Any(button => AutomationProperties.GetName(button) == "A150"),
                "actual complete 150-row ODS grid mounts with final row not yet materialized");
            var shipments = grid.Sheet!;
            Require(shipments.ValueAt(new(148, 1)) == "-12.50" && shipments.ValueAt(new(149, 1)) == "+3" &&
                shipments.ValueAt(new(150, 1)) == "Final shipment" &&
                CachedKind(shipments, new(148, 1)) == "ExplicitFloat" &&
                CachedKind(shipments, new(149, 1)) == "ExplicitText" &&
                CachedKind(shipments, new(150, 1)) == "ExplicitText" && Original(),
                "exact cached signed displays and final offscreen row");
            Press(Cell("A1"), "physical first shipment before whole-sheet select-all");
            Require(FocusedGrid() && SelectedExactly("A1") && !Cells().Any(button => AutomationProperties.GetName(button) == "A150") &&
                Read() == sentinel && WholeCopy() is null, "actual first row focused, last row not mounted, no prior copy receipt");
            Chord(Key.A, PhysicalKey.A);
            Require(grid.SelectedAddress == "A1:A150" && Read() == sentinel && ReferenceEquals(grid.Sheet, shipments) &&
                WholeCopy() is { IsEffectivelyEnabled: true } && !single.IsEffectivelyEnabled && !oldRange.IsEffectivelyVisible,
                "actual select-all includes complete cached offscreen extent without writing clipboard");
            Chord(Key.C, PhysicalKey.C);
            var expectedShipments = Enumerable.Range(1, 147).Select(index => $"Shipment {index}")
                .Concat(["-12.50", "'+3", "Final shipment"]).ToArray();
            Require(Read() is { } shipmentClipboard && shipmentClipboard.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').SequenceEqual(expectedShipments) &&
                grid.SelectedAddress == "A1:A150" && ReferenceEquals(grid.Sheet, shipments) && Original(),
                "actual native clipboard includes all 150 rows and exact signed text escape from frozen scenario");
            Write(sentinel);
            Console.WriteLine("native ODS whole-sheet offscreen signed proof: actual 150 cached rows, typed -12.50 unchanged, explicit text +3 apostrophe-escaped, final unmounted row included");

            Refuse("Ambiguous", "Safe", 1, 2);
            Require(grid.Sheet!.ValueAt(new(1, 2)) == "=SUM(1,2)" &&
                CachedKind(grid.Sheet!, new(1, 2)) == "ExplicitText" &&
                single.IsEffectivelyEnabled && Read() == sentinel,
                "actual admitted cached formula-like text remains literal display but whole copy is refused without executing anything");
            Console.WriteLine("native ODS whole-sheet ambiguous prefix refusal: complete literal unsafe-text grid retains cell selection and clipboard sentinel");
            // Independent actual ODS parser snapshots isolate each unsafe
            // prefix/type, rather than letting a first invalid cell mask the
            // others in one sheet. No clipboard or project action here.
            var serializer = typeof(XlsxSheetPreview).Assembly.GetType("LiberCode.Core.Preview.OdsWholeSheetClipboard")
                ?.GetMethod("TryFormat", BindingFlags.Public | BindingFlags.Static);
            Require(serializer is not null, "actual ODS serializer exists");
            RefuseLiteral("office:value-type=\"string\"", "﹦SUM(1,2)", "ExplicitText");
            RefuseLiteral("office:value-type=\"string\"", "﹢" + "3", "ExplicitText");
            RefuseLiteral("office:value-type=\"string\"", "﹣" + "3", "ExplicitText");
            RefuseLiteral("office:value-type=\"string\"", "﹫" + "SUM(1,2)", "ExplicitText");
            RefuseLiteral("office:value-type=\"string\"", "−" + "3", "ExplicitText");
            RefuseLiteral("office:value-type=\"string\"", " +3", "ExplicitText");
            RefuseLiteral("", "+3", "Unknown");
            RefuseLiteral("office:value-type=\"float\" office:value=\"42\"", "+3", "Unknown");
            RefuseLiteral("office:value-type=\"float\" office:value=\"1e2\"", "+100", "Unknown");
            Require(Read() == sentinel && Original(), "independent unsafe cached formatter inputs never alter actual UI clipboard or original");
            Console.WriteLine("native ODS whole-sheet independent unsafe vectors: real cached compatibility signs, whitespace and unknown numeric provenance refused");

            void RefuseLiteral(string attribute, string literal, string kind)
            {
                using var memory = new MemoryStream();
                using (var zipped = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var mime = new StreamWriter(zipped.CreateEntry("mimetype", CompressionLevel.NoCompression).Open()))
                        mime.Write("application/vnd.oasis.opendocument.spreadsheet");
                    using var content = new StreamWriter(zipped.CreateEntry("content.xml").Open());
                    content.Write($$"""
                        <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                            xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                            xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                          <office:body><office:spreadsheet><table:table table:name="Literal"><table:table-row>
                            <table:table-cell office:value-type="string"><text:p>Safe</text:p></table:table-cell>
                            <table:table-cell {{attribute}}><text:p>{{literal}}</text:p></table:table-cell>
                          </table:table-row></table:table></office:spreadsheet></office:body>
                        </office:document-content>
                        """);
                }
                memory.Position = 0;
                var snapshot = OdsPreviewReader.Read(memory).GridSheets.Single();
                Require(snapshot.Navigation is { RowCount: 1, ColumnCount: 2 } &&
                    snapshot.ValueAt(new(1, 2)) == literal && CachedKind(snapshot, new(1, 2)) == kind &&
                    serializer!.Invoke(null, [snapshot]) is null,
                    "actual independent complete cached literal refuses exact " + literal);
            }

            PickSheet("Budget");
            WaitFor(() => ReferenceEquals(grid.Sheet, first) && grid.SelectedAddress == "A1" && WholeCopy() is null,
                "actual return to first sheet starts without old copy receipt");
            Press(Cell("A1"), "physical current first worksheet before retirement");
            Chord(Key.A, PhysicalKey.A);
            Require(WholeCopy() is { IsEffectivelyEnabled: true } && Read() == sentinel, "selection itself never writes clipboard");
            var stale = WholeCopy()!;
            Press(toggle, "physical switch to original ODS text retires whole receipt");
            WaitFor(() => !grid.IsEffectivelyVisible && fileLines.IsEffectivelyVisible && vm.InspectorFileText == originalText &&
                WholeCopy() is null, "original cached ODS text restored unchanged");
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
            Require(Read() == sentinel && Original(), "retired hidden sheet copy cannot write clipboard");
            Press(panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                ReferenceEquals(button.Command, vm.BackToInspectorFileTreeCommand)), "physical Files Back");
            WaitFor(() => !vm.IsFileViewerVisible, "actual ODS visit retires");
            Open(peerName, peer);
            WaitFor(() => fileLines.IsEffectivelyVisible && vm.InspectorFileLines.Any(line => line.Text == "const unrelated = 7;") &&
                grid.Sheet is null && WholeCopy() is null, "actual independent peer text owns current viewer");
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
            Require(Read() == sentinel && Original(), "retired sheet cannot copy to current peer clipboard");
            Console.WriteLine("native ODS whole sheet accepted: actual primary+A/C exact two cached worksheets, only whole-selection receipt, invalid and retired refused");

            void Refuse(string name, string initial, int rows, int columns)
            {
                PickSheet(name);
                WaitFor(() => SheetLabel(picker.SelectedItem) == name && grid.Sheet?.Navigation is { } nav &&
                    nav.RowCount == rows && nav.ColumnCount == columns && grid.SelectedAddress == "A1" && grid.SelectedValue == initial,
                    "actual invalid cached worksheet mounts complete " + name);
                Press(Cell("A1"), "physical invalid worksheet A1 " + name);
                Chord(Key.A, PhysicalKey.A); Chord(Key.C, PhysicalKey.C);
                Require(grid.SelectedAddress == "A1" && grid.SelectedValue == initial && WholeCopy() is null &&
                    !oldRange.IsEffectivelyVisible && Read() == sentinel && Original(), "actual whole-sheet copy refuses " + name);
            }
            // Same fixture compiles against old product without the type API.
            // The final check reads actual mounted immutable parser metadata.
            static string? CachedKind(XlsxSheetPreview sheet, XlsxGridCell cell)
            {
                var types = typeof(XlsxSheetPreview).GetProperty("OdsCellTypes")?.GetValue(sheet);
                return types?.GetType().GetMethod("GetKind")?.Invoke(types, [cell])?.ToString();
            }
            bool FocusedGrid() => window.FocusManager?.GetFocusedElement() is Visual focused &&
                (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused));
            void Chord(Key key, PhysicalKey physical) => GridKey(key, physical, RawInputModifiers.Control);
            void GridKey(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, null); window.KeyRelease(key, modifiers, physical, null); Pump(100);
            }
            Button? WholeCopy() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "InspectorOdsCopyWholeSheet" && button.IsEffectivelyVisible && button.Bounds.Width > 0);
            bool SelectedExactly(params string[] expected) => Cells().Where(button => button.Classes.Contains("selected"))
                .Select(AutomationProperties.GetName).OrderBy(name => name, StringComparer.Ordinal)
                .SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            Button Cell(string name)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == name)) is not null,
                    "actual visible cached cell " + name);
                return found!;
            }
            void Open(string name, string path)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                    button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local Files row " + name);
                Press(row!, "physical local Files row " + name);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && vm.IsFileViewerVisible, "actual current file path");
            }
            static string? SheetLabel(object? item) => item as string ?? item?.GetType().GetProperty("Name")?.GetValue(item) as string;
            void PickSheet(string name)
            {
                picker.BringIntoView();
                var at = PhysicalHit(picker, window, "actual native ODS sheet chooser");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                ComboBoxItem? item = null;
                WaitFor(() => picker.IsDropDownOpen && (item = window.OpenedPopups.Select(popup => popup.Child).OfType<Visual>()
                    .SelectMany(root => root.GetVisualDescendants()).Concat(picker.GetVisualDescendants()).OfType<ComboBoxItem>()
                    .Distinct().SingleOrDefault(option => option.IsEffectivelyVisible && SheetLabel(option.Content) == name)) is
                    { Bounds: { Width: > 0, Height: > 0 } }, "actual mounted sheet choice " + name);
                var host = TopLevel.GetTopLevel(item!)!;
                var pick = PhysicalHit(item!, host, "actual native sheet popup target");
                host.MouseMove(pick); host.MouseDown(pick, MouseButton.Left); host.MouseUp(pick, MouseButton.Left); Pump(120);
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView(); var at = PhysicalHit(button, window, reason);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(120);
            }
            static Point PhysicalHit(Control surface, TopLevel top, string reason)
            {
                Point? located = null;
                WaitFor(() =>
                {
                    if (surface is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                        if (surface.TranslatePoint(new Point(surface.Bounds.Width*x, surface.Bounds.Height*y), top) is { } point &&
                            top.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, surface) || surface.IsVisualAncestorOf(hit)))
                        { located = point; return true; }
                    return false;
                }, reason);
                return located!.Value;
            }
            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Write(string value) => clipboard.SetTextAsync(value).GetAwaiter().GetResult();
            bool Original() => File.ReadAllBytes(ods).SequenceEqual(odsBytes) && File.ReadAllBytes(peer).SequenceEqual(peerBytes) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
