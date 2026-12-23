using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Existing ODS text cache expands legitimate repeated rows/cells.
    // This fixture observes the same values in the read-only coordinate grid.
    internal static async Task NativeOdsRepeatedGrid()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-ods-repeated-grid-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var ods = Path.Combine(root, "repeated.ods");
            using (var archive = new ZipArchive(File.Create(ods), ZipArchiveMode.Create))
            {
                Put("mimetype", "application/vnd.oasis.opendocument.spreadsheet", CompressionLevel.NoCompression);
                Put("content.xml", """
                    <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                        xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                        xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                      <office:body><office:spreadsheet>
                        <table:table table:name="Budget fixture">
                          <table:table-row>
                            <table:table-cell office:value-type="string"><text:p>Research &amp; design</text:p></table:table-cell>
                            <table:table-cell office:value-type="float" office:value="42"/>
                            <table:table-cell office:value-type="string"><text:p>Budget total</text:p></table:table-cell>
                          </table:table-row>
                          <table:table-row table:number-rows-repeated="2">
                            <table:table-cell office:value-type="string"><text:p>January</text:p></table:table-cell>
                            <table:table-cell table:number-columns-repeated="2" office:value-type="float" office:value="12"/>
                          </table:table-row>
                        </table:table>
                        <table:table table:name="Inventory fixture">
                          <table:table-row>
                            <table:table-cell office:value-type="string"><text:p>Widgets</text:p></table:table-cell>
                            <table:table-cell office:value-type="float" office:value="7"/>
                            <table:table-cell office:value-type="string"><text:p>Boxes</text:p></table:table-cell>
                          </table:table-row>
                          <table:table-row>
                            <table:table-cell office:value-type="string"><text:p>Cables</text:p></table:table-cell>
                            <table:table-cell office:value-type="float" office:value="91"/>
                            <table:table-cell office:value-type="float" office:value="27"/>
                          </table:table-row>
                        </table:table>
                      </office:spreadsheet></office:body>
                    </office:document-content>
                    """);
                void Put(string name, string content, CompressionLevel compression = CompressionLevel.Optimal)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name, compression).Open());
                    writer.Write(content);
                }
            }

            var bytes = File.ReadAllBytes(ods);
            using (var source = new MemoryStream(bytes, writable: false))
            {
                var cached = LiberCode.Core.Preview.OdsPreviewReader.Read(source);
                Require(!cached.Truncated && cached.Sheets.Count == 2 &&
                    cached.Sheets[0].Rows.Count == 3 &&
                    cached.Sheets[0].Rows[1].SequenceEqual(["January", "12", "12"]) &&
                    cached.Sheets[0].Rows[2].SequenceEqual(["January", "12", "12"]),
                    "preflight actual ODS reader already expands complete repeated cached row/cell coordinates");
            }
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:ods-repeated-grid-fixture", root);
            var thread = store.CreateThread("ods-repeated-grid-fixture", "Fixture", "Read-only OpenDocument worksheet", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert ODS fixture disables app updates before constructing persistent workspace");
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            vm.ActiveThread = thread;
            var inspector = new RightPanelTabs();
            var chip = new InlineFileChip { File = new(Path.GetFileName(ods), ods, null, "", "DOC") };
            var links = new StackPanel { Children = { chip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(160);
            Press((Button)chip.Content!, "physical authorized local ODS chip");
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == ods && fileLines.IsEffectivelyVisible &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text is { } text && text.Contains("Research & design", StringComparison.Ordinal) &&
                    text.Contains("42", StringComparison.Ordinal) && text.Contains("Budget total", StringComparison.Ordinal)) &&
                vm.InspectorFileText.Contains("Budget fixture", StringComparison.Ordinal) &&
                vm.InspectorFileText.Split('\n').Count(line => line.Contains("January", StringComparison.Ordinal) && line.Contains("12", StringComparison.Ordinal)) == 2 &&
                vm.InspectorFileText.Contains("Inventory fixture", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Widgets", StringComparison.Ordinal),
                "the exact local ODS opens in the mounted native read-only text preview");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing &&
                File.ReadAllBytes(ods).SequenceEqual(bytes) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "preflight shows cached ODS text without write or execution");
            var originalText = vm.InspectorFileText;
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            var grid = inspector.FindControl<Control>("InspectorXlsxGrid")!;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var picker = inspector.FindControl<ComboBox>("InspectorXlsxSheetChoice")!;
            Console.WriteLine("native ODS repeated grid preflight: actual owned local ODS shows both named worksheets and cached values in text mode; source ZIP unchanged");
            if (!toggle.IsEffectivelyVisible && !grid.IsEffectivelyVisible && !picker.IsEffectivelyVisible)
                Console.WriteLine("native ODS repeated grid old outcome: valid expanded repeated cached ODS is text-only and lacks visible grid and sheet chooser");
            Require(toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled,
                "native ODS repeated grid red: a bounded ordinary ODS worksheet with exact repeated coordinates must offer the read-only grid");
            Press(toggle, "physical ODS grid toggle");
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && address.Text == "A1" &&
                picker.IsEffectivelyVisible && picker.Items.Cast<object>().Select(SheetLabel)
                    .SequenceEqual(["Budget fixture", "Inventory fixture"]) &&
                SheetLabel(picker.SelectedItem) == "Budget fixture",
                "the first cached ODS worksheet mounts with the exact ordered sheet choices");
            Press(Cell("B1"), "physical first-sheet cached cell");
            Require(address.Text == "B1" && value.Text == "42", "the selected ODS cell displays its original cached numeric value");
            Arrow(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
            Require(address.Text == "B2" && value.Text == "12", "physical arrow reaches the next cached row");
            Press(Cell("C3"), "physical repeated row and column");
            Require(address.Text == "C3" && value.Text == "12", "repeated row and column are independent selectable coordinates");
            Arrow(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.None);
            Require(address.Text == "C2" && value.Text == "12", "physical arrow traverses two separate repeated row coordinates");
            PickSheet("Inventory fixture");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Inventory fixture" &&
                grid.IsEffectivelyVisible && address.Text == "A1" && value.Text == "Widgets",
                "the second actual worksheet replaces the first grid and starts its own selection");
            Press(Cell("B2"), "physical second-sheet cached cell");
            Require(address.Text == "B2" && value.Text == "91", "the selected second-sheet cell has the second worksheet value, not the first sheet value");
            PickSheet("Budget fixture");
            WaitFor(() => SheetLabel(picker.SelectedItem) == "Budget fixture" &&
                grid.IsEffectivelyVisible && address.Text == "A1" && value.Text == "Research & design",
                "returning to the first worksheet restores its values and resets selection");
            Press(Cell("B2"), "physical returned first-sheet cached cell");
            Require(address.Text == "B2" && value.Text == "12", "returning first-sheet selection reads its own cached value");
            Press(toggle, "physical return to original ODS text");
            WaitFor(() => fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible &&
                vm.InspectorFileText == originalText, "text mode retains original cached content");
            Require(File.ReadAllBytes(ods).SequenceEqual(bytes) && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the original ODS ZIP and thread history are unchanged");
            Console.WriteLine("native ODS repeated grid accepted: ordered physical sheet choice, per-sheet selected cached values and reset selection; text restored and source ZIP unchanged");

            static string? SheetLabel(object? item) =>
                item as string ?? item?.GetType().GetProperty("Name")?.GetValue(item) as string;

            void PickSheet(string name)
            {
                picker.BringIntoView();
                var point = PhysicalHit(picker, window!, "actual ODS worksheet chooser owns pointer hit");
                window!.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                ComboBoxItem? item = null;
                WaitFor(() => picker.IsDropDownOpen && (item = window.OpenedPopups.Select(popup => popup.Child).OfType<Visual>()
                    .SelectMany(popupRoot => popupRoot.GetVisualDescendants()).Concat(picker.GetVisualDescendants()).OfType<ComboBoxItem>()
                    .Distinct().SingleOrDefault(choice => choice.IsEffectivelyVisible && SheetLabel(choice.Content) == name)) is
                        { Bounds: { Width: > 0, Height: > 0 } }, "the exact ODS worksheet choice mounts as a native popup target");
                var itemHost = TopLevel.GetTopLevel(item!) ?? throw new InvalidOperationException("Worksheet choice has no popup host.");
                var click = PhysicalHit(item!, itemHost, "actual popup pointer hits requested ODS worksheet row");
                itemHost.MouseMove(click); itemHost.MouseDown(click, MouseButton.Left); itemHost.MouseUp(click, MouseButton.Left);
                Pump(120);
            }

            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = grid.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell") &&
                    AutomationProperties.GetName(button) == label)) is not null,
                    $"visible physical ODS cell {label}");
                return found!;
            }

            void Arrow(Key key, PhysicalKey physical, RawInputModifiers modifiers)
            {
                Require(window!.FocusManager?.GetFocusedElement() is Visual focused &&
                    (ReferenceEquals(focused, grid) || grid.IsVisualAncestorOf(focused)), "the actual ODS grid owns keyboard focus");
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(100);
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
