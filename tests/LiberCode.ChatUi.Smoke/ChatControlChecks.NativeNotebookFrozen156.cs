using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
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
    // Frozen FilePreviewPanel.test.ts:156: exact saved notebook output.
    // Native presents inert line-numbered text, not browser HTML or notebook execution.
    internal static void NativeNotebookFrozen156()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "notebook-frozen-156";
        const string draft = "Keep original notebook conversation draft";
        const string peerText = "Separate saved notebook peer";
        const string frozen = """
            {"nbformat":4,"metadata":{"language_info":{"name":"python"}},"cells":[
              {"cell_type":"markdown","source":["# Results"]},
              {"cell_type":"code","source":["print(42)"],"outputs":[
                {"output_type":"stream","text":["\n  "]},
                {"output_type":"display_data","data":{}},
                {"data":{"text/html":[""]}},
                {"data":{"text/html":[],"text/plain":"array fallback"}},
                {"data":{"text/html":"","text/plain":"\u001b[1mstring fallback\u001b[0m"}},
                {"data":{"text/html":"  ","text/plain":"space fallback"}},
                {"output_type":"stream","text":["\u001b[","32m42\u001b[0m\n"]},
                {"output_type":"stream","name":"stderr","text":["\r 10%|#         |","\r100%|##########|\n","done\r\n","🚀 ready\rX\n"]},
                {"data":{"text/html":["<b>Results</b>"],"text/plain":["Results"]}},
                {"output_type":"display_data","data":{"text/markdown":["| a |\n","|---|"]}},
                {"data":{"text/plain":"plain wins","text/markdown":"**markdown**"}},
                {"data":{"text/plain":"","text/markdown":"**ready**"}},
                {"data":{"text/plain":"\u001b[0m\u001b[2K\u001b[?25l\u001b]0;title\u0007\u001b]0;title\u001b\\","text/markdown":"ANSI fallback"}},
                {"output_type":"stream","name":"stdout","text":"Status: 10%"},
                {"output_type":"stream","name":"stdout","text":["\r","Status: Done\n"]},
                {"output_type":"stream","name":"stderr","text":"\rDiagnostic"},
                {"output_type":"stream","name":"stdout","text":"Keep this"},
                {"output_type":"display_data","data":{"text/plain":"Saved result"}},
                {"output_type":"stream","name":"stdout","text":"\rNext"},
                {"output_type":"display_data","data":{"text/plain":"\u001b]0;Analysis\u0007Finished\u001b]2;x\u001b\\"}},
                {"output_type":"stream","name":"stdout","text":"\u001b]0;Run\u0007Streamed"},
                {"output_type":"display_data","data":{"text/plain":"\u009d0;C1\u009cEight-bit"}},
                {"output_type":"display_data","data":{"text/plain":"\u001b]0;Analysis\u009cKept\u0007Done"}}
              ]}
            ]}
            """;
        // Independent frozen parser witness, including the original BEL.
        string[] exactOutputs =
        [
            "array fallback", "string fallback", "space fallback", "42\n", "100%|##########|\ndone\nX  ready\n",
            "<b>Results</b>", "| a |\n|---|", "plain wins", "**ready**", "ANSI fallback", "Status: Done\n",
            "Diagnostic", "Keep this", "Saved result", "Next", "Finished", "Streamed", "Eight-bit", "Kept\u0007Done"
        ];
        // Native display is numbered literal rows; its established inert control
        // filtering omits the last saved BEL, while the original file/parser keep it.
        string[] visible =
        [
            "Jupyter Notebook · python", "Markdown [1]", "# Results", "In [2]", "print(42)",
            "Out", "array fallback", "Out", "string fallback", "Out", "space fallback",
            "Out", "42", "", "Out", "100%|##########|", "done", "X  ready", "",
            "Out · HTML source", "<b>Results</b>", "Out", "| a |", "|---|",
            "Out", "plain wins", "Out", "**ready**", "Out", "ANSI fallback", "Out", "Status: Done", "",
            "Out", "Diagnostic", "Out", "Keep this", "Out", "Saved result", "Out", "Next",
            "Out", "Finished", "Out", "Streamed", "Out", "Eight-bit", "Out", "KeptDone"
        ];
        var source = Encoding.UTF8.GetBytes(frozen);
        var parsed = SavedNotebookPreview.Parse(source);
        Require(parsed.Language == "python" && parsed.Cells.Count == 2 &&
            parsed.Cells[0].Kind == SavedNotebookCellKind.Markdown && parsed.Cells[0].Source == "# Results" &&
            parsed.Cells[0].Outputs.Count == 0 && parsed.Cells[1].Kind == SavedNotebookCellKind.Code &&
            parsed.Cells[1].Source == "print(42)" && parsed.Plots.Count == 0 && !parsed.HasOmittedPlots &&
            parsed.Cells[1].Outputs.Select(output => output.Text).SequenceEqual(exactOutputs) &&
            parsed.Cells[1].Outputs.Select(output => output.Kind).SequenceEqual(exactOutputs.Select(text =>
                text == "<b>Results</b>" ? SavedNotebookOutputKind.HtmlSource : SavedNotebookOutputKind.Text)),
            "the existing native parser has all nineteen exact frozen outputs, original BEL and inert HTML kind");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var notebook = Path.Combine(checkout.FullName, "frozen.ipynb");
        var peer = Path.Combine(checkout.FullName, "peer.ipynb");
        var peerSource = Encoding.UTF8.GetBytes("""
            {"nbformat":4,"cells":[{"cell_type":"markdown","source":"Separate saved notebook peer"}]}
            """);
        File.WriteAllBytes(notebook, source);
        File.WriteAllBytes(peer, peerSource);
        var sourceTime = File.GetLastWriteTimeUtc(notebook);
        var peerTime = File.GetLastWriteTimeUtc(peer);
        var db = Path.Combine(fixture.Root.FullName, "preview.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        var thread = store.CreateThread(project, "Fixture", "Frozen saved notebook", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var records = Records();
        var savedDraft = observer.ReadComposerDraftWriteGuard(thread.ThreadId);
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "inert notebook fixture disables app updates before constructing the workspace");
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ActiveThread = vm.Threads.Single(record => record.ThreadId == thread.ThreadId);
        var inspector = new RightPanelTabs();
        var chip = new InlineFileChip { File = new("frozen.ipynb", notebook, null, "", "DOC") };
        var peerChip = new InlineFileChip { File = new("peer.ipynb", peer, null, "", "DOC") };
        var links = new StackPanel { Children = { chip, peerChip } };
        var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
        Grid.SetColumn(inspector, 1);
        var window = new Window { Width = 1120, Height = 800, Content = host, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(160);
            var lines = inspector.FindControl<ItemsControl>("FileLines")!;
            Press((Button)chip.Content!, "actual authorized disposable notebook file chip");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == notebook && lines.IsEffectivelyVisible &&
                vm.InspectorFileLines.Count == visible.Length && Rows().Length == visible.Length,
                "all actual notebook preview rows are mounted in existing read-only Files");
            var selectedFile = vm.ActiveInspectorFile!;
            var expectedLines = visible.Select((text, index) => (Number: index + 1, Text: text)).ToArray();
            var expectedText = string.Concat(visible.Select((text, index) =>
                (index + 1).ToString(CultureInfo.InvariantCulture).PadLeft(4) + "  " + text + "\n"));
            var actual = Rows();
            Require(actual.Select(row => (((InspectorFileLine)row.DataContext!).Number, row.Text ?? "")).
                    SequenceEqual(expectedLines) &&
                vm.InspectorFileLines.Select(row => (row.Number, row.Text)).SequenceEqual(expectedLines) &&
                vm.InspectorFileText == expectedText && !vm.CanStartInspectorTextEdit && !vm.IsInspectorTextEditing &&
                !vm.HasInspectorHtmlDocument && vm.InspectorNotebookMedia is null && !vm.HasInspectorNotebookMedia &&
                vm.Providers.Count == 0 && vm.SendPromptCommand.ExecutionTask is null && Durable(),
                "actual mounted exact ordered text includes all nineteen outputs, inert HTML source, CR/ANSI text and blank lines, no executable or editable route");
            Console.WriteLine("Native notebook frozen 156 preflight: actual mounted all nineteen saved outputs in order, literal HTML and exact inert control filtering; source, draft and peer untouched.");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing actual native clipboard.");
            foreach (var literal in new[] { "X  ready", "<b>Results</b>", "Status: Done", "Eight-bit", "KeptDone" })
            {
                var row = Rows().Single(item => item.Text == literal);
                row.BringIntoView(); Pump(75);
                Point? point = null;
                WaitFor(() =>
                {
                    foreach (var rect in row.TextLayout.HitTestTextRange(0, 1))
                        if (rect.Width > 0 && rect.Height > 0 &&
                            row.TranslatePoint(new Point(row.Padding.Left + rect.Center.X, row.Padding.Top + rect.Center.Y), window) is { } at &&
                            window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)))
                        { point = at; return true; }
                    return false;
                }, "exact rendered notebook row owns a real first-glyph physical point");
                clipboard.SetTextAsync("untouched notebook copy sentinel").GetAwaiter().GetResult();
                var at = point ?? throw new InvalidOperationException("Missing exact notebook row hit.");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                WaitFor(() => row.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), row),
                    "physical notebook row owns native keyboard focus");
                window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                Pump(50);
                Require(row.SelectedText == literal &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "untouched notebook copy sentinel" &&
                    ReferenceEquals(vm.ActiveInspectorFile, selectedFile),
                    "the real native selection is exactly one inert rendered notebook row, not an automatic copy");
                window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
                window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == literal,
                    "actual physical clipboard preserves exact visible notebook row: " + literal);
                Require(ReferenceEquals(vm.ActiveInspectorFile, selectedFile) && Durable() && vm.InspectorFileText == expectedText,
                    "each physical row copy leaves the saved notebook owner and original bytes unchanged");
            }
            Console.WriteLine("Native notebook frozen 156 copy: actual CR progress, literal HTML, merged stream, C1 and inert BEL-filtered text selected and copied exactly.");
            Press((Button)peerChip.Content!, "actual switch to separate saved notebook");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == peer && !ReferenceEquals(vm.ActiveInspectorFile, selectedFile) &&
                Rows().Select(row => (((InspectorFileLine)row.DataContext!).Number, row.Text ?? "")).SequenceEqual(
                    [(1, "Jupyter Notebook · text"), (2, "Markdown [1]"), (3, peerText)]) &&
                Rows().All(row => string.IsNullOrEmpty(row.SelectedText) && row.SelectionStart == row.SelectionEnd) &&
                !vm.InspectorFileText.Contains("<b>Results</b>", StringComparison.Ordinal),
                "switching the actual local file retires the previous notebook owner, visible rows and selection");
            Require(Durable() && vm.Providers.Count == 0 && vm.SendPromptCommand.ExecutionTask is null &&
                !vm.IsInspectorTextEditing && !vm.CanStartInspectorTextEdit,
                "all native saved-output viewing and copying leaves exact independent source, peer, drafts and queue intact");
            Console.WriteLine("Native notebook frozen 156 accepted: all nineteen actual native saved outputs, five physical row copies and peer retirement with immutable sources.");

            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.Bounds.Height > 0 &&
                    row.DataContext is InspectorFileLine { Number: > 0 })
                .Select(row => (Row: row, Y: row.TranslatePoint(default, window)?.Y))
                .Where(item => item.Y is not null).OrderBy(item => item.Y).Select(item => item.Row).ToArray();
            void Press(Button button, string reason)
            {
                button.BringIntoView();
                Point? target = null;
                WaitFor(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                    foreach (var x in new[] { .5, .85, .15 })
                        if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } at &&
                            window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                        { target = at; return true; }
                    return false;
                }, reason);
                var at = target ?? throw new InvalidOperationException("Missing actual notebook chip hit.");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(100);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        string[] Records() => observer.ListThreads().Select(record =>
            JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord)).ToArray();
        bool Durable() => Records().SequenceEqual(records) && observer.ReadComposerDraftWriteGuard(thread.ThreadId) == savedDraft &&
            observer.ReadComposerQueue().Count == 0 && File.ReadAllBytes(notebook).SequenceEqual(source) &&
            File.ReadAllBytes(peer).SequenceEqual(peerSource) && File.GetLastWriteTimeUtc(notebook) == sourceTime &&
            File.GetLastWriteTimeUtc(peer) == peerTime && checkout.EnumerateFileSystemInfos().Count() == 2;
    }
}
