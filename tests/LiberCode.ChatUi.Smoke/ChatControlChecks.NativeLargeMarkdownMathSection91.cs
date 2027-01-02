using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen markdownChunks.test.ts:91: the exact bounded display math
    // subvector keeps a blank line inside its complete original delimiters.
    // Native existing italic literal-TeX block only; no HTML or TeX engine.
    internal static void NativeLargeMarkdownMathSection91()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux synthetic read-only native Markdown fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "large-formula.md");
        const string needle = "Inside math";
        const string formula = "$$\n\nInside math\n$$";
        const string tex = "\nInside math";
        const string draft = "Independent unsent synthetic draft.";
        const string sentinel = "Unchanged native clipboard sentinel.";
        const string tail = "Past the first megabyte";
        // This ordinary prefix has 14 text lines and one empty line. The
        // frozen opener is line 16 and its original internal blank is line
        // 17, crossing exactly the native existing early section cut.
        var prefix = string.Concat(Enumerable.Range(1, 14).Select(i => $"Prior prose {i:D2}\n")) + "\n";
        var filler = new string('x', 4120) + "\n\n" + string.Concat(Enumerable.Repeat("short line\n\n", 16));
        var original = prefix + formula + "\n\n" + string.Concat(Enumerable.Repeat(filler, 260)) + tail + "\n";
        var bytes = new UTF8Encoding(false).GetBytes(original);
        File.WriteAllBytes(path, bytes);
        var authoredMTime = File.GetLastWriteTimeUtc(path);
        Require(bytes.Length is > 1024 * 1024 and < 2 * 1024 * 1024 &&
            original.IndexOf(tail, StringComparison.Ordinal) > 1024 * 1024 && prefix.Count(c => c == '\n') == 15 &&
            TranscriptMarkdown.TryReadNativeDisplayMath(formula.Split('\n'), 0, out var admitted, out var after) &&
            admitted == tex && after == 4,
            "complete exact frozen formula admitted by existing native literal math parser, actual source exceeds ordinary preview budget");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        const string project = "large-md-math-section91";
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Read-only formula", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        vm.Settings.StopProviderBackgroundRefresh();
        Require(vm.Providers.Count == 0, "no configured provider may execute");
        var window = new MainWindow { Width = 1360, Height = 760, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var clipboard = window.Clipboard!;
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("large-formula.md", path, null, "", ""));
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
            var rows = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
            var query = panel.FindControl<TextBox>("InspectorMarkdownSourceFind")!;
            var count = panel.FindControl<TextBlock>("InspectorMarkdownSourceCount")!;
            var snippet = panel.FindControl<TextBlock>("InspectorMarkdownSourceSnippet")!;
            Await(() => toggle.IsEffectivelyVisible && !vm.CanStartInspectorTextEdit && vm.ActiveInspectorFile?.FullPath == path &&
                vm.InspectorFileText.Contains(needle, StringComparison.Ordinal) &&
                !vm.InspectorFileText.Contains(tail, StringComparison.Ordinal),
                "actual ordinary truncated source offers only existing read-only Markdown preview");
            var owner = vm.ActiveInspectorFile!;
            var context = vm.ComposerContextId;
            var visit = vm.ComposerDraftVisit;
            Require(context == thread.ThreadId, "exact current conversation owns the synthetic source");
            vm.IsRightPanelMaximized = true;
            Drive(400);
            PressControl(toggle);
            Await(() => rows.ItemsSource is IReadOnlyList<ReadOnlyMarkdownPreview> && rows.ItemsPanelRoot is VirtualizingStackPanel &&
                rows.ItemCount > 100 && viewport.IsEffectivelyVisible && viewport.Viewport.Width > 700,
                "existing physical read-only full preview is actually mounted and virtualized");
            var sections = (IReadOnlyList<ReadOnlyMarkdownPreview>)rows.ItemsSource!;
            var events = observer.GetEvents(thread.ThreadId).ToArray();
            Require(string.Concat(sections.Select(section => section.Source)) == original && sections.All(section =>
                section.Source.Length is > 0 and <= 4096 && section.Source.Count(c => c == '\n') <= 32) &&
                Unchanged() && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "existing full-source sections are byte-preserving and retain native hard size/line bounds");
            var openerOffset = prefix.Length;
            var innerOffset = original.IndexOf(needle, StringComparison.Ordinal);
            var closeOffset = prefix.Length + formula.Length - 2;
            var openerSection = SectionAt(openerOffset);
            var innerSection = SectionAt(innerOffset);
            var closerSection = SectionAt(closeOffset);
            Require(openerSection >= 0 && innerSection >= 0 && closerSection >= 0 &&
                !sections[openerSection].Literal && !sections[innerSection].Literal && !sections[closerSection].Literal,
                "exact authored delimiter and math body source positions have ordinary mounted section identities");
            Require(viewport.Focus(), "current read-only viewport can take actual focus");
            Press(Key.F, PhysicalKey.F, "f", RawInputModifiers.Control);
            Require(query.IsFocused && query.IsEffectivelyVisible && !vm.IsThreadFindOpen,
                "actual physical Mod+F enters only the retained native source Find");
            window.KeyTextInput(needle);
            Await(() => count.Text == "1/1" && snippet.Text?.Contains(needle, StringComparison.Ordinal) == true &&
                VisibleSection(innerSection) && FormulaRow() is not null,
                "existing source Find finds the unique exact raw inner math text and realizes its actual native row");
            Drive(360);
            var formulaRow = FormulaRow() ?? throw new InvalidOperationException("Missing actual native formula witness.");
            Require(VisibleSection(innerSection) && query.IsFocused && query.Text == needle && count.Text == "1/1" &&
                snippet.Text?.Contains(needle, StringComparison.Ordinal) == true && Unchanged() &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "the original raw source Find and actual retained file/clipboard remain exact after layout");
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            Await(() => !query.IsEffectivelyVisible && query.Text == "" && count.Text == "" &&
                snippet.Text == "" && FormulaRow() is not null,
                "actual Find closes without replacing or changing this retained source");
            formulaRow = FormulaRow()!;
            var visible = LiteralText(formulaRow);
            var start = visible.IndexOf(needle, StringComparison.Ordinal);
            Require(start >= 0 && visible.IndexOf(needle, start + needle.Length, StringComparison.Ordinal) < 0 &&
                formulaRow.TextLength == visible.Length && formulaRow.GetVisualAncestors().OfType<MarkdownBody>()
                    .FirstOrDefault() is { InertAttachment: true, ReadOnlyLocalTasks: true } &&
                Unchanged(), "the same actual inert native row contains exactly one selectable authored math word sequence");
            formulaRow.BringIntoView();
            Drive(100);
            Require(ReferenceEquals(FormulaRow(), formulaRow), "the real selected native row survives layout");
            var from = PointAt(formulaRow, start);
            var to = PointAt(formulaRow, start + needle.Length);
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            Require(formulaRow.IsFocused && formulaRow.SelectionStart == start && formulaRow.SelectionEnd == start,
                "actual physical pointer owns the literal native row caret at its authored start");
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Pump(80);
            Require(formulaRow.IsFocused && formulaRow.SelectedText == needle &&
                Math.Min(formulaRow.SelectionStart, formulaRow.SelectionEnd) == start &&
                Math.Max(formulaRow.SelectionStart, formulaRow.SelectionEnd) == start + needle.Length &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Unchanged(),
                "physical selection covers exactly the original authored words without altering source or clipboard");
            Press(Key.C, PhysicalKey.C, "c", RawInputModifiers.Control);
            Await(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == needle,
                "actual physical ordinary copy retains the exact original selected math words");
            Require(formulaRow.SelectedText == needle && Unchanged(), "native copy leaves exact retained selection and source intact");
            Console.WriteLine("Native large Markdown math 91 preflight: exact frozen literal formula, actual bounded virtual source positions, raw Find and physical exact inner words copy; owner and source unchanged.");

            var ordinary = !formulaRow.Classes.Contains("markdownDisplayMath") && visible.Contains(needle, StringComparison.Ordinal);
            var math = formulaRow.Classes.Contains("markdownDisplayMath") && formulaRow.FontStyle == FontStyle.Italic && formulaRow.Text == tex;
            var split = openerSection != innerSection && innerSection == closerSection &&
                sections[openerSection].Source.EndsWith("$$\n\n", StringComparison.Ordinal) &&
                sections[innerSection].Source.StartsWith("Inside math\n$$\n", StringComparison.Ordinal);
            var same = openerSection == innerSection && innerSection == closerSection &&
                sections[innerSection].Source.Contains(formula, StringComparison.Ordinal);
            Require(ordinary || math, "actual row must be ordinary literal text or the existing exact native formula block");
            Console.WriteLine($"Native large Markdown math 91 measured: split={split}; complete={same}; ordinary={ordinary}; formula={math}; immutable source.");
            if (split && ordinary && !math)
                Console.WriteLine("Native large Markdown math 91 old outcome: bounded preview cut at the frozen internal blank and rendered math words as ordinary prose instead of one native formula block.");
            Require(same && math && !ordinary && Unchanged(),
                "Native large Markdown math 91 regression: complete frozen bounded display math must stay one actual native formula block across its internal blank line");
            Console.WriteLine("Native large Markdown math 91 accepted: exact complete frozen literal formula remains one native inert display block; bounded sections, raw Find, physical copy and owner/source unchanged.");

            bool Unchanged() => ReferenceEquals(vm.ActiveInspectorFile, owner) &&
                vm.ComposerContextId == context && vm.ComposerDraftVisit == visit && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.IsFileViewerVisible && !vm.IsInspectorTextEditing && !vm.CanStartInspectorTextEdit && !vm.IsThreadFindOpen &&
                viewport.IsEffectivelyVisible && ReferenceEquals(rows.ItemsSource, sections) && rows.GetRealizedContainers().Count() < 50 &&
                File.GetLastWriteTimeUtc(path) == authoredMTime && File.ReadAllBytes(path).SequenceEqual(bytes) &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                observer.GetEvents(thread.ThreadId).SequenceEqual(events) && observer.ReadComposerQueue().Count == 0;

            int SectionAt(int offset)
            {
                var startOffset = 0;
                for (var i = 0; i < sections.Count; i++)
                {
                    var endOffset = startOffset + sections[i].Source.Length;
                    if (offset >= startOffset && offset < endOffset) return i;
                    startOffset = endOffset;
                }
                return -1;
            }

            bool VisibleSection(int index) => rows.ContainerFromIndex(index) is { IsArrangeValid: true, IsEffectivelyVisible: true } section &&
                ReferenceEquals(section.DataContext, sections[index]) && section.Bounds.Height > 0 &&
                section.TranslatePoint(default, viewport) is { } origin &&
                origin.Y < viewport.Viewport.Height && origin.Y + section.Bounds.Height > 0;

            FindTextBlock? FormulaRow() => rows.ContainerFromIndex(innerSection)?.GetVisualDescendants().OfType<FindTextBlock>()
                .SingleOrDefault(row => row.IsEffectivelyVisible && row.IsArrangeValid && row.Bounds.Height > 0 &&
                    LiteralText(row).Contains(needle, StringComparison.Ordinal));
            static string LiteralText(FindTextBlock row) => row.Text is { Length: > 0 } text ? text : row.Inlines?.Text ?? "";

            Point PointAt(FindTextBlock row, int index)
            {
                var caret = row.TextLayout.HitTestTextPosition(index);
                var y = Math.Clamp(row.Padding.Top + caret.Center.Y, .5, row.Bounds.Height - .5);
                for (var x = .5; x < row.Bounds.Width; x += .5)
                {
                    var p = new Point(x, y);
                    if (row.OffsetAt(p) == index && row.TranslatePoint(p, window) is { } at &&
                        window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, row) || row.IsVisualAncestorOf(hit)))
                        return at;
                }
                throw new InvalidOperationException("No exact physical formula row caret hit.");
            }

            void PressControl(Control target)
            {
                var point = Center(target, window);
                Require(target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.Bounds.Width > 0 &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                    "the existing actual read-only toggle owns its measured physical hit");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(75);
            }
        }
        finally
        {
            window.Close();
            vm.CloseOrchestration();
        }

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(85);
        }

        static void Await(Func<bool> ready, string reason)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) Drive(45);
            Require(ready(), reason);
        }

        static void Drive(int milliseconds)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Pump(8);
                using var expiry = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(expiry.Token);
                Pump(8);
            } while (elapsed.ElapsedMilliseconds < milliseconds);
        }
    }
}
