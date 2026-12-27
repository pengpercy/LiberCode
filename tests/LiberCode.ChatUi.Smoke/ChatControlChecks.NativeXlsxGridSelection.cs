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
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen sheet-cells.test.ts:13, two near-top hidden-row/merge
    // vectors; not an unbounded workbook selection or full canvas.
    internal static async Task NativeXlsxGridSelection()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-xlsx-grid-");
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
                      <cols><col min="2" max="2" hidden="1"/></cols>
                      <sheetData>
                        <row r="1"><c r="A1" t="inlineStr"><is><t>Grid header</t></is></c></row>
                        <row r="2"><c r="A2"><v>20</v></c><c r="B2"><v>2000</v></c><c r="C2"><v>21</v></c><c r="D2"><v>22</v></c></row>
                        <row r="3" hidden="1"><c r="D3"><v>3000</v></c></row>
                        <row r="4" hidden="1"><c r="D4"><v>4000</v></c></row>
                        <row r="5"><c r="C5"><f>1+1</f><v>42</v></c><c r="F5"><v>55</v></c></row>
                        <row r="6"><c r="A6"><v>60</v></c></row>
                      </sheetData>
                      <mergeCells count="2"><mergeCell ref="D3:E4"/><mergeCell ref="C5:E5"/></mergeCells>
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
            store.WriteSetting("project.location:xlsx-grid-fixture", root);
            var thread = store.CreateThread("xlsx-grid-fixture", "Fixture", "Read-only worksheet", Selection);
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
                    line.IsEffectivelyVisible && line.Text?.EndsWith("Grid header", StringComparison.Ordinal) == true) &&
                vm.InspectorFileText.Contains("42", StringComparison.Ordinal),
                "the exact owned single-sheet workbook already opens in the mounted native read-only text preview");
            Require(!vm.InspectorFileText.Contains("1+1", StringComparison.Ordinal) && !vm.CanStartInspectorTextEdit &&
                !vm.IsInspectorTextEditing && File.ReadAllBytes(xlsx).SequenceEqual(bytes),
                "preflight proves original cached values and no formula or file editing");
            var originalText = vm.InspectorFileText;
            Console.WriteLine("native XLSX grid preflight: actual authorized single-sheet text preview displays saved value 42; unchanged workbook bytes");

            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle");
            if (toggle is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
                Console.WriteLine("native XLSX grid old outcome: the actual cached XLSX preview has no usable cell grid toggle");
            Require(toggle is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "native XLSX grid red: an owned read-only XLSX snapshot must offer native cell selection without replacing text preview");
            Press(toggle!, "physical XLSX grid toggle");
            var grid = inspector.FindControl<Control>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var copy = inspector.FindControl<Button>("InspectorXlsxCopyCell")!;
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && address.Text == "A1",
                "grid mounts from the same cached sheet with first visible cell selected");
            Require(!Cells().Any(button => AutomationProperties.GetName(button) is "B2" or "D3" or "D4"),
                "hidden column B and hidden rows 3 and 4 are absent from the visible cell viewport");

            Press(Cell("D2"), "physical visible D2 cell");
            WaitFor(() => address.Text == "D2" && value.Text == "22", "D2 selects exact cached value");
            Arrow(Key.Down, PhysicalKey.ArrowDown);
            WaitFor(() => address.Text == "C5" && value.Text == "42",
                "Down crosses the hidden rows and the hidden merge, resolves visible C5:E5 to C5");
            Press(Cell("D5"), "physical covered cell D5");
            Require(address.Text == "C5" && value.Text == "42", "covered merged cell click selects its existing cached anchor");
            Press(Cell("A2"), "physical visible A2 cell");
            Arrow(Key.Right, PhysicalKey.ArrowRight);
            WaitFor(() => address.Text == "C2" && value.Text == "21", "Right skips hidden column B");
            Press(Cell("E5"), "physical covered cell E5");
            WaitFor(() => address.Text == "C5" && value.Text == "42", "second covered cell selects the same exact anchor");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("before cached cell copy");
            Press(copy, "physical copy-selected-cell button");
            Require(await clipboard.TryGetTextAsync() == "42" && !vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing &&
                File.ReadAllBytes(xlsx).SequenceEqual(bytes), "copy emits only cached cell text and never writes or evaluates the workbook");

            // Common primary+C should work for the exact current cached
            // single cell too, not just the already implemented range route.
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(copy.Focus() && ReferenceEquals(window.FocusManager?.GetFocusedElement(), copy),
                "the exact external Copy button can own focus outside the grid");
            await clipboard.SetTextAsync("outside-grid clipboard sentinel");
            window.KeyPress(Key.C, primary, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
            Pump(100);
            Require(await clipboard.TryGetTextAsync() == "outside-grid clipboard sentinel",
                "primary+C outside the grid does not acquire cell-copy authority");
            Press(Cell("E5"), "physical reselect merged cached anchor before keyboard copy");
            WaitFor(() => grid.IsFocused && address.Text == "C5" && value.Text == "42" && copy.IsEffectivelyEnabled,
                "exact current grid has keyboard focus, one cached anchor and its real enabled copy button");
            await clipboard.SetTextAsync("before keyboard cell copy");
            window.KeyPress(Key.C, primary | RawInputModifiers.Shift, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary | RawInputModifiers.Shift, PhysicalKey.C, null);
            Pump(100);
            Require(await clipboard.TryGetTextAsync() == "before keyboard cell copy",
                "extra Shift modifier does not claim the single-cell shortcut");
            Console.WriteLine("native XLSX single-cell keyboard preflight: mounted actual C5 merged anchor, exact focus, enabled pointer button already copied cached 42, sentinel intact");
            window.KeyPress(Key.C, primary, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
            Pump(150);
            Require(await clipboard.TryGetTextAsync() == "42",
                "native XLSX single-cell keyboard red: primary+C on the focused cached cell must copy its exact saved value");
            Require(address.Text == "C5" && value.Text == "42" && grid.IsFocused &&
                !vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing && File.ReadAllBytes(xlsx).SequenceEqual(bytes),
                "single-cell keyboard copy preserves exact owned selection and workbook");
            // The existing per-window clipboard observer fires synchronously
            // immediately before platform handoff. Exercise an equal-valued
            // reselect via the mounted owned cell routes during that event.
            var ownerType = typeof(InspectorXlsxGrid).Assembly.GetType("LiberCode.Controls.WindowClipboardWrites")!;
            var observer = (ClipboardWriteObserver)ownerType.GetMethod("For", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, [window])!;
            // SelectedAddress and SelectedValue are ordinary independent
            // Avalonia notifications. Reenter the actual focused shortcut
            // during the address notification before the new value arrives.
            var cachedGrid = (InspectorXlsxGrid)grid;
            var mixedWitness = false;
            var insideNotification = false;
            var shortcutDelivered = false;
            var writeNotifications = 0;
            void ObserveWrite() => writeNotifications++;
            void ObserveReenteredShortcut(object? sender, KeyEventArgs args)
            {
                if (insideNotification && args.Key == Key.C &&
                    args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
                    shortcutDelivered = true;
            }
            void CopyWhileAddressPublishes(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (change.Property != InspectorXlsxGrid.SelectedAddressProperty || cachedGrid.SelectedAddress != "F5") return;
                mixedWitness = cachedGrid.SelectedValue == "42" && cachedGrid.IsFocused;
                insideNotification = true;
                try
                {
                    window!.KeyPress(Key.C, primary, PhysicalKey.C, null);
                    window!.KeyRelease(Key.C, primary, PhysicalKey.C, null);
                }
                finally { insideNotification = false; }
            }
            await clipboard.SetTextAsync("partial direct-property notification sentinel");
            observer.Starting += ObserveWrite;
            grid.AddHandler(InputElement.KeyDownEvent, ObserveReenteredShortcut, RoutingStrategies.Tunnel, handledEventsToo: true);
            grid.PropertyChanged += CopyWhileAddressPublishes;
            try { Arrow(Key.Right, PhysicalKey.ArrowRight); }
            finally
            {
                grid.PropertyChanged -= CopyWhileAddressPublishes;
                grid.RemoveHandler(InputElement.KeyDownEvent, ObserveReenteredShortcut);
                observer.Starting -= ObserveWrite;
            }
            Require(mixedWitness && shortcutDelivered && writeNotifications == 0 &&
                address.Text == "F5" && value.Text == "55" &&
                await clipboard.TryGetTextAsync() == "partial direct-property notification sentinel",
                "real reentered shortcut during split address/value publication cannot copy a mixed cached-cell snapshot");
            window.KeyPress(Key.C, primary, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
            Pump(150);
            Require(await clipboard.TryGetTextAsync() == "55", "fully published F5 can still be copied by a fresh focused shortcut");
            Press(Cell("E5"), "physical cached anchor before equal-selection ABA");
            WaitFor(() => grid.IsFocused && address.Text == "C5" && value.Text == "42",
                "physical reselect restores exact merged anchor before clipboard observer");

            var alternative = Cell("A2");
            var sameAnchor = Cell("E5");
            var reselected = false;
            void Reselect()
            {
                alternative.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var moved = address.Text == "A2";
                sameAnchor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                reselected = moved && address.Text == "C5" && value.Text == "42";
            }
            await clipboard.SetTextAsync("equal-selection ABA sentinel");
            observer.Starting += Reselect;
            try
            {
                window.KeyPress(Key.C, primary, PhysicalKey.C, null);
                window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
                Pump(150);
            }
            finally { observer.Starting -= Reselect; }
            Require(reselected && grid.IsFocused && await clipboard.TryGetTextAsync() == "equal-selection ABA sentinel",
                "old single-cell copy cannot authorize a later equal selection during synchronous clipboard handoff");
            window.KeyPress(Key.C, primary, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
            Pump(150);
            Require(await clipboard.TryGetTextAsync() == "42" && File.ReadAllBytes(xlsx).SequenceEqual(bytes),
                "fresh deliberate primary+C after equal-selection ABA still copies the current cached value");

            Press(toggle!, "physical return to existing text preview");
            WaitFor(() => !grid.IsEffectivelyVisible && fileLines.IsEffectivelyVisible && vm.InspectorFileText == originalText,
                "text preview retains its original data independently of the read-only grid");
            Press(toggle!, "physical reopen grid within same visit");
            WaitFor(() => grid.IsEffectivelyVisible, "grid mounts in same owned visit");
            Press(Cell("D5"), "select anchor before leaving workbook");
            Press((Button)otherChip.Content!, "physical unrelated text file chip");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == other && !grid.IsEffectivelyVisible &&
                !toggle!.IsEffectivelyVisible && vm.InspectorFileText.Contains("Unrelated source text.", StringComparison.Ordinal),
                "leaving XLSX retires hidden grid ownership");
            Press((Button)xlsxChip.Content!, "physical reopen same workbook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == xlsx && fileLines.IsEffectivelyVisible &&
                toggle!.IsEffectivelyVisible && !grid.IsEffectivelyVisible,
                "new file visit reopens the original text preview");
            Press(toggle!, "physical new visit grid");
            WaitFor(() => address.Text == "A1" && value.Text == "Grid header",
                "new XLSX visit cannot carry the previous C5 selection");
            // Opening a synthetic completed native agent uses the real side
            // conversation route. Files can then remount the parent's cached
            // workbook while the side-agent identity is intentionally retained.
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var delegations = (DelegationCoordinator)typeof(MainWindowViewModel)
                .GetField("_delegations", hidden)!.GetValue(vm)!;
            delegations.ApplyNative(thread.ThreadId, "fixture-native-scope", "fixture-native-agent",
                "Synthetic completed native agent", Selection, DelegatedTaskState.Completed, "Inert fixture only.");
            AgentRunRow? nativeRow = null;
            WaitFor(() => (nativeRow = vm.FinishedAgentRuns.SingleOrDefault(row =>
                row.Task.IsNative && row.Task.ParentThreadId == thread.ThreadId &&
                row.Task.NativeScope == "fixture-native-scope")) is not null,
                "actual finished native-agent row is projected from the synthetic local coordinator");
            typeof(MainWindowViewModel).GetMethod("OpenAgentRun", hidden)!.Invoke(vm, [nativeRow!, false]);
            WaitFor(() => vm.IsViewingNativeAgent && vm.IsSideThreadTab &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && !grid.IsEffectivelyVisible,
                "the real side conversation route mounted the native agent, not a direct flag assignment");
            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => vm.IsViewingNativeAgent && vm.IsFilesTab &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == xlsx &&
                fileLines.IsEffectivelyVisible && toggle!.IsEffectivelyEnabled,
                "the actual Files remount retains the native-agent side identity and original parent workbook");
            Press(toggle!, "physical grid toggle after native-agent side view");
            Press(Cell("A2"), "physical cached cell on the remounted parent workbook");
            WaitFor(() => vm.IsViewingNativeAgent && grid.IsFocused && address.Text == "A2" &&
                value.Text == "20" && copy.IsEffectivelyEnabled,
                "the exact parent worksheet retains a visible enabled ordinary single-cell action");
            await clipboard.SetTextAsync("retained native-agent keyboard sentinel");
            window.KeyPress(Key.C, primary, PhysicalKey.C, null);
            window.KeyRelease(Key.C, primary, PhysicalKey.C, null);
            Pump(100);
            Require(await clipboard.TryGetTextAsync() == "retained native-agent keyboard sentinel",
                "the new keyboard shortcut remains deliberately scoped away from native-agent viewing");
            Press(copy, "physical existing single-cell Copy button while native-agent side identity is retained");
            Require(await clipboard.TryGetTextAsync() == "20" && vm.IsViewingNativeAgent &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile?.FullPath == xlsx &&
                File.ReadAllBytes(xlsx).SequenceEqual(bytes) && store.ReadComposerQueue().Count == 0,
                "the existing pointer action still copies the exact cached parent worksheet without changing source or sending");
            Console.WriteLine("native XLSX agent side remount accepted: retained native-agent identity denies new keyboard route but physical existing Copy remains exact.");
            Require(File.ReadAllBytes(xlsx).SequenceEqual(bytes) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the read-only grid and navigation do not mutate workbook bytes or send any prompt");
            Console.WriteLine("native XLSX grid accepted: physical cell selection, hidden spans, merged anchor, cached copy, exact visit reset");

            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
                    $"visible physical worksheet cell {label}");
                return found!;
            }
            void Arrow(Key key, PhysicalKey physical)
            {
                Require(window!.FocusManager?.GetFocusedElement() is Visual focused &&
                    (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused)), "the actual grid owns keyboard focus");
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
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
