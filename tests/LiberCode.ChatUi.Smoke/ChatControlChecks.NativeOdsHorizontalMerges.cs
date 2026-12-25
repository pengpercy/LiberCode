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
    // Native ODS canonical horizontal merges only. Cached data is read from
    // the existing same-snapshot parser; no browser/cross-platform claim.
    internal static async Task NativeOdsHorizontalMerges()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-ods-horizontal-merges-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var ods = Path.Combine(root, "merged.ods");
            const string left = "<table:table-cell table:number-columns-spanned=\"3\" office:value-type=\"string\"><text:p>Left title</text:p></table:table-cell>";
            const string right = "<table:table-cell table:number-columns-spanned=\"3\" office:value-type=\"string\"><text:p>Right title</text:p></table:table-cell>";
            const string covered = "<table:covered-table-cell/>";
            const string middle = "<table:table-cell office:value-type=\"string\"><text:p>Middle</text:p></table:table-cell>";
            const string final = "<table:table-cell office:value-type=\"string\"><text:p>Tail</text:p></table:table-cell>";
            var row = left + covered + covered + middle + right + covered + covered + final;
            Write(ods, "<table:table-row>" + row + "</table:table-row>");
            var invalidRows = new (string Name, string Content)[]
            {
                ("missing-covered", left + covered + middle + final),
                ("overlap", left + covered + right + covered + covered + final),
                ("orphan-covered", covered + final),
                ("nonempty-covered", left + "<table:covered-table-cell><text:p>Ignored</text:p></table:covered-table-cell>" + covered + final),
                ("vertical-span", left.Replace("office:value-type", "table:number-rows-spanned=\"2\" office:value-type") + covered + covered + final),
                ("formula", left.Replace("office:value-type", "table:formula=\"of:=1+1\" office:value-type") + covered + covered + final),
                ("style", left.Replace("office:value-type", "table:style-name=\"unknown\" office:value-type") + covered + covered + final),
                ("external", left.Replace("office:value-type", "xlink:href=\"https://invalid.invalid/never-read\" office:value-type") + covered + covered + final),
                ("row-repeat", row),
                ("hidden-row", row)
            };
            var invalidPaths = new List<string>();
            foreach (var (name, content) in invalidRows)
            {
                var path = Path.Combine(root, name + ".ods");
                var attrs = name == "row-repeat" ? " table:number-rows-repeated=\"2\"" :
                    name == "hidden-row" ? " table:visibility=\"collapse\"" : "";
                Write(path, "<table:table-row" + attrs + ">" + content + "</table:table-row>");
                invalidPaths.Add(path);
            }
            var mountedInvalidPaths = invalidPaths.ToArray();
            var parserOnly = new (string Name, string Content)[]
            {
                ("zero-span", left.Replace("spanned=\"3\"", "spanned=\"0\"") + covered + covered + final),
                ("leading-zero-span", left.Replace("spanned=\"3\"", "spanned=\"03\"") + covered + covered + final),
                ("signed-span", left.Replace("spanned=\"3\"", "spanned=\"+3\"") + covered + covered + final),
                ("oversized-span", left.Replace("spanned=\"3\"", "spanned=\"51\"") + covered + covered + final),
                ("extra-cover", left + covered + covered + covered + final),
                ("orphan-end-cover", final + covered),
                ("covered-repeat", left + "<table:covered-table-cell table:number-columns-repeated=\"2\"/>" + final),
                ("covered-value-attribute", left + "<table:covered-table-cell office:value-type=\"string\"/>" + covered + final),
                ("anchor-repeat", left.Replace("office:value-type", "table:number-columns-repeated=\"2\" office:value-type") + covered + covered + final),
                ("merge-past-column-limit", string.Concat(Enumerable.Repeat(middle, 49)) + left + covered + covered + final)
            };
            foreach (var (name, content) in parserOnly)
            {
                var path = Path.Combine(root, name + ".ods");
                Write(path, "<table:table-row>" + content + "</table:table-row>");
                invalidPaths.Add(path);
            }
            var snapshots = new[] { ods }.Concat(invalidPaths).ToDictionary(path => path, File.ReadAllBytes);
            void Write(string path, string rows)
            {
                using var archive = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
                Put("mimetype", "application/vnd.oasis.opendocument.spreadsheet", CompressionLevel.NoCompression);
                Put("content.xml", """
                    <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                        xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                        xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                        xmlns:xlink="http://www.w3.org/1999/xlink">
                      <office:body><office:spreadsheet><table:table table:name="Merged fixture">
                    """ + rows + """
                    </table:table></office:spreadsheet></office:body></office:document-content>
                    """);
                void Put(string name, string content, CompressionLevel compression = CompressionLevel.Optimal)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(name, compression).Open());
                    writer.Write(content);
                }
            }

            // Exercise the actual bounded parser against all malformed or
            // unsupported structures from their same authorized local bytes.
            foreach (var path in invalidPaths)
            {
                using var data = new MemoryStream(snapshots[path], writable: false);
                var parsed = LiberCode.Core.Preview.OdsPreviewReader.Read(data);
                Require(parsed.GridSheets.Count == 0 && parsed.Sheets.Count == 1 &&
                    parsed.Sheets[0].Rows.Any(r => r.Contains("Tail") || r.Contains("Left title") || r.Contains("Middle")),
                    "invalid/unsupported merged coordinates preserve cached text but expose no grid: " + Path.GetFileName(path));
            }
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:ods-merge-fixture", root);
            var thread = store.CreateThread("ods-merge-fixture", "Fixture", "Read-only merged ODS worksheet", Selection);
            const string draft = "Preserve this unsent draft.";
            store.WriteComposerDraft(thread.ThreadId, draft);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert ODS fixture disables app updates before constructing persistent workspace");
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, null);
            vm.ActiveThread = thread;
            var inspector = new RightPanelTabs();
            var chips = new[] { ods }.Concat(mountedInvalidPaths).ToDictionary(path => path, path =>
                new InlineFileChip { File = new(Path.GetFileName(path), path, null, "", "DOC") });
            var links = new StackPanel();
            foreach (var chip in chips.Values) links.Children.Add(chip);
            var host = new Grid { ColumnDefinitions = new("230,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1440, Height = 820, Content = host, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(160);
            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            var toggle = inspector.FindControl<Button>("InspectorXlsxGridToggle")!;
            var grid = inspector.FindControl<Control>("InspectorXlsxGrid")!;
            foreach (var path in mountedInvalidPaths)
            {
                Press((Button)chips[path].Content!, "physical authorized invalid ODS chip");
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == path && fileLines.IsEffectivelyVisible &&
                    fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                        line.IsEffectivelyVisible && line.Text is { } value && value.Contains("Tail", StringComparison.Ordinal)) &&
                    !toggle.IsEffectivelyVisible && !grid.IsEffectivelyVisible && !vm.CanStartInspectorTextEdit,
                    "invalid or unsupported merged sheet remains actual read-only cached text: " + Path.GetFileName(path));
            }
            Press((Button)chips[ods].Content!, "physical authorized canonical merged ODS chip");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == ods && fileLines.IsEffectivelyVisible &&
                fileLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                    line.IsEffectivelyVisible && line.Text is { } text && text.Contains("Left title", StringComparison.Ordinal) &&
                    text.Contains("Right title", StringComparison.Ordinal) && text.Contains("Tail", StringComparison.Ordinal)),
                "canonical merged sheet already shows cached text in actual native preview");
            Require(!vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing && Original(),
                "preflight shows cached ODS text without write or execution");
            Console.WriteLine("native ODS horizontal merges preflight: malformed/unsupported local sheets remain text; canonical merged sheet cached text and all source bytes unchanged");
            var originalText = vm.InspectorFileText;
            var address = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellAddress")!;
            var value = inspector.FindControl<TextBlock>("InspectorXlsxSelectedCellValue")!;
            var copy = inspector.FindControl<Button>("InspectorXlsxCopyCell")!;
            var rangeCopy = inspector.FindControl<Button>("InspectorXlsxCopyRange")!;
            var actualGrid = (InspectorXlsxGrid)grid;
            Require(toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled,
                "native ODS horizontal merges red: a complete canonical horizontal merged worksheet has no native grid");
            Press(toggle, "physical canonical merged ODS grid toggle");
            WaitFor(() => grid.IsEffectivelyVisible && !fileLines.IsEffectivelyVisible && address.Text == "A1",
                "native merged cached grid mounts with first anchor");
            Press(Cell("A1"), "physical first merged title");
            Require(address.Text == "A1" && value.Text == "Left title" && copy.IsEffectivelyEnabled &&
                SelectedExactly("A1", "B1", "C1"), "canonical A1:C1 merge paints entire selected region");
            Press(Cell("B1"), "physical covered cell resolves its A1 anchor");
            Require(address.Text == "A1" && value.Text == "Left title" && SelectedExactly("A1", "B1", "C1"),
                "explicit covered cell cannot become an independent cached value");
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("untouched range copy");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Require(address.Text == "A1:D1" && SelectedExactly("A1", "B1", "C1", "D1"),
                "physical Shift+Right extends beyond first merge");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Require(address.Text == "A1:E1" && SelectedExactly("A1", "B1", "C1", "D1", "E1", "F1", "G1") &&
                !copy.IsEffectivelyEnabled && value.Text == "" && !vm.AllowInspectorXlsxRangeCopy &&
                !actualGrid.CanCopyRange && !rangeCopy.IsEffectivelyVisible &&
                await clipboard.TryGetTextAsync() == "untouched range copy",
                "range focus is the second merge anchor with actual complete painted coverage, no single cell copied");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.None);
            Require(address.Text == "H1" && value.Text == "Tail" && SelectedExactly("H1") && copy.IsEffectivelyEnabled,
                "ordinary Right from range focus E1 moves beyond merged E1:G1 and collapses exactly to H1");
            Press(copy, "physical cached single-cell copy from H1");
            Require(await clipboard.TryGetTextAsync() == "Tail", "cached single-cell copy remains exact");
            Press(Cell("A1"), "physical first anchor for horizontal shrink");
            Arrow(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Arrow(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
            Require(address.Text == "A1" && value.Text == "Left title" && SelectedExactly("A1", "B1", "C1"),
                "physical reverse extension collapses to original merged anchor");
            Press(toggle, "physical return to original cached text");
            WaitFor(() => fileLines.IsEffectivelyVisible && !grid.IsEffectivelyVisible && vm.InspectorFileText == originalText,
                "cached text projection remains exact after merge selection");
            Press((Button)chips[invalidPaths[0]].Content!, "physical malformed peer after merged grid");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == invalidPaths[0] && fileLines.IsEffectivelyVisible &&
                !toggle.IsEffectivelyVisible && !grid.IsEffectivelyVisible, "malformed peer owns text with no stale grid");
            Press((Button)chips[ods].Content!, "physical return to canonical merged sheet");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == ods && toggle.IsEffectivelyVisible, "canonical sheet owns new visit");
            Press(toggle, "physical merged grid on fresh visit");
            Require(address.Text == "A1" && SelectedExactly("A1", "B1", "C1") && Original(),
                "return resets selection without any source or draft edits");
            Console.WriteLine("native ODS horizontal merges accepted: canonical A1:C1 and E1:G1 real merged cells, range move to H1, copy and malformed text fallback, source and drafts unchanged");

            bool Original() => snapshots.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)) &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerDraft(thread.ThreadId) == draft &&
                store.ReadComposerQueue().Count == 0 && vm.ComposerText == draft;
            IEnumerable<Button> Cells() => grid.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("xlsxGridCell"));
            bool SelectedExactly(params string[] expected) => Cells().Where(button => button.Classes.Contains("selected"))
                .Select(AutomationProperties.GetName).OrderBy(name => name, StringComparer.Ordinal)
                .SequenceEqual(expected.OrderBy(name => name, StringComparer.Ordinal));
            Button Cell(string label)
            {
                Button? found = null;
                WaitFor(() => (found = Cells().SingleOrDefault(button => AutomationProperties.GetName(button) == label)) is not null,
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
