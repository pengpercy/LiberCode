using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Diagnostic only: physical source selection starting at a syntax-run boundary.
    // Frozen ReadOnlySourcePreview.tsx:135-147 preserves pointer/copy behavior.
    // No browser or full-row parity claim.
    internal static void NativeInspectorSourceSyntaxDrag()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-source-syntax-drag-fixture", draft = "Preserve the unsent draft.";
        const string source = "const count = 42;\r\n/* block starts\r\nconst inside = 99;\r\n*/ const after = 7;\r\n\tconst label = 'sample';\n";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var code = Path.Combine(checkout.FullName, "alpha.ts");
        var plain = Path.Combine(checkout.FullName, "alpha.txt");
        File.WriteAllText(code, source);
        File.WriteAllText(plain, source);
        var original = File.ReadAllBytes(code);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Read-only source syntax", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured providers");
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            vm.SelectInspectorTabCommand.Execute("Files");
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing local synthetic clipboard.");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            const string sentinel = "clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();

            Open("alpha.txt", plain);
            var plainRows = Rows();
            var plainMetrics = Metrics(plainRows);
            Require(plainRows.All(row => Ink(row).All(color => color == DefaultInk(row))),
                "identical unsupported text peer has only its actual ordinary foreground");
            var plainDrag = PhysicalDrag(plainRows, "plain");
            Require(plainDrag, "plain identical source accepts the exact physical token-boundary cross-line range");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Back(); Open("alpha.ts", code);
            var codeRows = Rows();
            var codeMetrics = Metrics(codeRows);
            Require(SameMetrics(plainMetrics, codeMetrics) && Original() &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "actual code/text peers retain exact literal rows, wrap and caret hit-test geometry without source/session writes");
            var actual = codeRows.Select(Ink).ToArray();
            Console.WriteLine("native source syntax preflight: exact mixed-EOL TypeScript and identical text peer mounted, literal rows and measured caret geometry equal, source/draft unchanged");
            if (codeRows.Select((row, i) => actual[i].All(color => color == DefaultInk(row))).All(value => value))
                throw new InvalidOperationException("native source syntax red: mounted TypeScript source has only ordinary foreground");
            var dark = codeRows[0].ActualThemeVariant == ThemeVariant.Dark;
            var keyword = Color.FromUInt32(dark ? 0xffff7b72u : 0xffa40e26u);
            var number = Color.FromUInt32(dark ? 0xffffa657u : 0xff953800u);
            var comment = Color.FromUInt32(dark ? 0xff9da7b1u : 0xff57606au);
            var quoted = Color.FromUInt32(dark ? 0xffa5d6ffu : 0xff0a3069u);
            Require(SpanInk(0, "const", keyword) && SpanInk(0, "42", number) &&
                actual[1].All(color => color == comment) && actual[2].All(color => color == comment) &&
                SpanInk(3, "*/", comment) && SpanInk(3, "const", keyword) && SpanInk(3, "7", number) &&
                SpanInk(4, "'sample'", quoted),
                "actual native shaped runs color keyword/number/string and preserve the multiline block comment through its closing delimiter");
            bool SpanInk(int row, string token, Color expected)
            {
                var offset = codeRows[row].Text!.IndexOf(token, StringComparison.Ordinal);
                return offset >= 0 && actual[row].Skip(offset).Take(token.Length).SequenceEqual(Enumerable.Repeat(expected, token.Length));
            }

            var coloredDrag = PhysicalDrag(codeRows, "colored");
            if (!coloredDrag)
                throw new InvalidOperationException("native source syntax drag diagnostic: real plain token-boundary range succeeded but colored range failed");
            Back(); Open("alpha.txt", plain);
            Require(Rows().All(row => Ink(row).All(color => color == DefaultInk(row))) && Original(),
                "peer resets to ordinary foreground, source/session unchanged");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Require(PhysicalDrag(Rows(), "plain-return"), "plain peer retains genuine physical cross-line range after return");
            Console.WriteLine("native source syntax drag diagnostic accepted: actual same-text plain and colored token-boundary drag/copy, plain peer return, exact persisted state");

            bool PhysicalDrag(FindTextBlock[] rows, string label)
            {
                // Start immediately to the right of the first token-space
                // boundary, as with the existing native Changes selection
                // witness. End at an ordinary interior comment character.
                const int startOffset = 6, endOffset = 6;
                var startRow = rows[0];
                var endRow = rows[2];
                var from = Caret(startRow, startOffset);
                var to = Caret(endRow, endOffset);
                var startHit = window.InputHitTest(from);
                var endHit = window.InputHitTest(to);
                Require(startRow.IsArrangeValid && endRow.IsArrangeValid &&
                    startRow.IsEffectivelyVisible && endRow.IsEffectivelyVisible &&
                    startRow.Bounds.Height > 0 && endRow.Bounds.Height > 0,
                    "the actual source rows are arranged before physical input");
                // Do not require the candidate start to hit the desired row
                // before acting: actual wrong hit is the bug under diagnosis.
                // A peer or tooltip overlay is NOT an intended red marker.
                var startOwner = ReferenceEquals(startHit, startRow);
                var endOwner = ReferenceEquals(endHit, endRow);
                Console.WriteLine($"native source syntax drag {label}: start={startHit?.GetType().Name ?? "null"}, end={endHit?.GetType().Name ?? "null"}, from={from}, to={to}");
                Require(endOwner, "actual drag target hits the exact mounted source line, not an overlay");
                Require(startOwner || startHit is Grid grid && ReferenceEquals(grid.DataContext, startRow.DataContext),
                    "start is inside the expected source row, not a different surface");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(to, RawInputModifiers.LeftMouseButton);
                window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
                Pump(80);
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel && Original(),
                    "physical drag alone never changes clipboard, source or draft");
                KeyStroke(Key.C, PhysicalKey.C, "c", primary);
                WaitFor(() => !vm.CopyingInspectorContents, "physical copy settles");
                var actualCopy = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                var expected = source[startOffset..(source.IndexOf("const inside", StringComparison.Ordinal) + endOffset)];
                Console.WriteLine($"native source syntax drag {label} outcome: startOwner={startOwner}, endOwner={endOwner}, focus={startRow.IsFocused}, exact={actualCopy == expected}, bytes={actualCopy?.Length ?? 0}");
                Require(Original(), "physical selection/copy preserve exact file and persisted session");
                return startOwner && startRow.IsFocused && actualCopy == expected;
            }

            Point Caret(FindTextBlock row, int offset)
            {
                var caret = row.TextLayout.HitTestTextPosition(offset);
                var local = new Point(row.Padding.Left + caret.Left + .5, row.Padding.Top + caret.Center.Y);
                var hit = row.TextLayout.HitTestPoint(local - new Point(row.Padding.Left, row.Padding.Top)).CharacterHit;
                Require(hit.FirstCharacterIndex + hit.TrailingLength == offset, "measured actual caret location maps to the exact expected offset");
                return row.TranslatePoint(local, window) ?? throw new InvalidOperationException("Detached source row.");
            }

            FindTextBlock[] Rows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(r => r.IsEffectivelyVisible && r.DataContext is InspectorFileLine { Number: > 0 } row && row.Number <= 5)
                .OrderBy(r => ((InspectorFileLine)r.DataContext!).Number).ToArray();

            void Open(string name, string expected)
            {
                Button? row = null;
                WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("file-tree-row") &&
                    b.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name)) is not null,
                    "actual local Files row mounts " + name);
                Click(window, row!);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == expected && vm.IsFileViewerVisible &&
                    Rows() is { Length: 5 } visible && visible.Select(item => item.Text).SequenceEqual(
                        new[] { "const count = 42;", "/* block starts", "const inside = 99;", "*/ const after = 7;", "\tconst label = 'sample';" }) &&
                    visible.All(item => item.TextLayout.TextLines.Count > 0 && item.Bounds.Height > 0),
                    "the exact native source rows and shaped layouts are mounted");
                Pump(100);
            }
            void Back()
            {
                Click(window, panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand)));
                WaitFor(() => vm.IsFileTreeVisible && !lines.IsEffectivelyVisible, "actual Files Back retires source owner");
            }
            bool Original() => File.ReadAllBytes(code).SequenceEqual(original) && File.ReadAllBytes(plain).SequenceEqual(original) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0;
            void KeyStroke(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol); Pump(90);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static Color DefaultInk(FindTextBlock row) => (row.Foreground as ISolidColorBrush)?.Color ??
            throw new InvalidOperationException("Expected ordinary native foreground color.");
        static Color[] Ink(FindTextBlock row)
        {
            var runs = row.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .Where(run => run.Text.Length > 0).ToArray();
            Require(string.Concat(runs.Select(run => run.Text.ToString())) == row.Text,
                "actual shaped text runs retain the exact source literal and logical offsets");
            return runs.SelectMany(run => Enumerable.Repeat(
                (run.Properties?.ForegroundBrush as ISolidColorBrush)?.Color ??
                    throw new InvalidOperationException("Missing shaped run foreground color."), run.Text.Length)).ToArray();
        }
        static (double Height, double Width, Rect[] Carets)[] Metrics(FindTextBlock[] rows) => rows.Select(row =>
            (row.Bounds.Height, row.TextLayout.WidthIncludingTrailingWhitespace, Enumerable.Range(0, row.Text!.Length + 1)
                .Select(i => row.TextLayout.HitTestTextPosition(i)).ToArray())).ToArray();
        static bool SameMetrics((double Height, double Width, Rect[] Carets)[] first,
            (double Height, double Width, Rect[] Carets)[] second) =>
            first.Length == second.Length && first.Zip(second).All(pair =>
                Math.Abs(pair.First.Height - pair.Second.Height) < .5 && Math.Abs(pair.First.Width - pair.Second.Width) < .5 &&
                pair.First.Carets.Length == pair.Second.Carets.Length && pair.First.Carets.Zip(pair.Second.Carets).All(c =>
                    Math.Abs(c.First.X - c.Second.X) < .5 && Math.Abs(c.First.Y - c.Second.Y) < .5 &&
                    Math.Abs(c.First.Height - c.Second.Height) < .5 && Math.Abs(c.First.Width - c.Second.Width) < .5));
    }
}
