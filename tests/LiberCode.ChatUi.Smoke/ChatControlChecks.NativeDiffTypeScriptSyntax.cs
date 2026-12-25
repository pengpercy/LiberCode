using System.Diagnostics;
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
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 DiffPanel.tsx:2028-2035 uses theme and preferredHighlighter.
    // This native witness only covers ordinary local complete literal
    // TypeScript replacement from line 1 on both independent sides.
    internal static void NativeDiffTypeScriptSyntax()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-diff-typescript-syntax", draft = "Keep exact unsent review draft.";
        const string plainPath = "alpha.txt", codePath = "beta.ts";
        string[] paths = [plainPath, codePath];
        string[] before = [
            "const oldCount = 42;",
            "/* old comment opens",
            "const oldInside = 99;",
            "*/ const oldAfter = 7;",
            "const oldLabel = 'old-sample';"
        ];
        string[] after = [
            "const newCount = 84;",
            "const newLabel = 'new-sample';",
            "/* new comment begins",
            "const newInside = 88;",
            "*/ const newAfter = 9;"
        ];
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }.All(key =>
                Environment.GetEnvironmentVariable(key) is null), "isolated local Git fixture has no credentials/update/outbound protocol");
        Git("init", "-qb", "main");
        Git("config", "user.name", "Fixture");
        Git("config", "user.email", "fixture@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.autocrlf", "false");
        Git("config", "core.hooksPath", Path.Combine(checkout, ".git", "no-hooks"));
        foreach (var path in paths) File.WriteAllText(Path.Combine(checkout, path), string.Join('\n', before) + "\n");
        Git("add", "--", ".");
        Git("commit", "-qm", "fixture base");
        var head = Git("rev-parse", "HEAD");
        var index = Git("ls-files", "--stage");
        foreach (var path in paths) File.WriteAllText(Path.Combine(checkout, path), string.Join('\n', after) + "\n");
        var original = paths.Select(path => File.ReadAllBytes(Path.Combine(checkout, path))).ToArray();
        var patch = Git("diff", "--no-ext-diff", "HEAD");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Review native literal TypeScript diff", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(150);
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var outer = panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => vm.IsRightPanelOpen && vm.IsDiffTab && !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual(paths), "actual local Changes contains exact .txt and .ts paths");
            var plain = vm.InspectorDiffFiles.Single(file => file.RelativePath == plainPath);
            var code = vm.InspectorDiffFiles.Single(file => file.RelativePath == codePath);
            var files = vm.InspectorDiffFiles.ToArray();
            var plainRaw = plain.Lines.ToArray();
            var codeRaw = code.Lines.ToArray();
            var expectedMarkers = Enumerable.Range(1, 5).Select(i => "-" + i)
                .Concat(Enumerable.Range(1, 5).Select(i => "+" + i)).ToArray();
            var expectedLiteral = before.Concat(after).ToArray();
            Require(files.All(file => file.Status == "M" && !file.IsBinary && file.FullVersions is null &&
                file.AddedLines == 5 && file.RemovedLines == 5 && file.Lines.Count == 10 &&
                file.Lines.Select(line => line.Marker + line.Number).SequenceEqual(expectedMarkers) &&
                file.Lines.Select(line => line.Source).SequenceEqual(expectedLiteral) && file.Lines.All(line => line.CutNote is null)) &&
                vm.InspectorHunks is null && GitUnchanged(),
                "actual Git supplies each entire literal side from line 1, no context, omitted line, clipped text, binary or full-version/hunk overlay");
            WaitFor(() => FilePanel(plain) is not null && FilePanel(code) is not null, "both exact native Changes file containers are mounted");
            if (!plain.IsExpanded) Press(Disclosure(plain));
            WaitFor(() => Ready(plain), "the exact unsupported text peer's actual native ten rows are painted");
            if (!code.IsExpanded) Press(Disclosure(code));
            WaitFor(() => Ready(code) && Ready(plain), "both complete independent literal diff sides are actually mounted and arranged");
            var plainGrids = Grids(plain);
            var codeGrids = Grids(code);
            var plainRows = plainGrids.Select(TextRow).ToArray();
            var codeRows = codeGrids.Select(TextRow).ToArray();
            Require(plainRows.Select(row => row.Text).SequenceEqual(expectedLiteral) &&
                codeRows.Select(row => row.Text).SequenceEqual(expectedLiteral) &&
                Grids(plain).Select(grid => (DiffLine)grid.DataContext!).Select(line => line.Marker + line.Number).SequenceEqual(expectedMarkers) &&
                Grids(code).Select(grid => (DiffLine)grid.DataContext!).Select(line => line.Marker + line.Number).SequenceEqual(expectedMarkers),
                "the actual mounted selectable literals have exact native row boundaries, markers and numbered independent replacement sides");
            var plainInk = plainRows.Select(Ink).ToArray();
            Require(plainRows.Select((row, i) => plainInk[i].All(color => color == DefaultInk(row))).All(value => value),
                "actual unsupported identical text peer keeps its ordinary native foreground");
            var plainBackground = plainGrids.Select(RowBackground).ToArray();
            var codeBackground = codeGrids.Select(RowBackground).ToArray();
            Require(plainBackground.SequenceEqual(codeBackground) && plainBackground[0] != plainBackground[5],
                "existing real deletion/addition background ink is unchanged between the code and text peers");
            Require(SameMetrics(plainRows, codeRows) && SnapshotUnchanged(),
                "the code and plain peers retain exact native wrap, shaped line, baseline and every caret hit-test geometry");
            var actual = codeRows.Select(Ink).ToArray();

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            const string sentinel = "isolated clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var selected = codeRows[5];
            var selectedSource = selected.DataContext;
            BringNear(selected);
            var from = Caret(selected, 6);
            var to = Caret(selected, 14);
            Require(window.InputHitTest(from) is Visual hit && (hit == selected || selected.IsVisualAncestorOf(hit)),
                "actual measured native diff code row owns physical text selection");
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => selected.IsFocused && selected.SelectedText == "newCount" &&
                Math.Min(selected.SelectionStart, selected.SelectionEnd) == 6 && Math.Max(selected.SelectionStart, selected.SelectionEnd) == 14,
                "actual physical source selection has the exact literal identifier and native range");
            Require(ReferenceEquals(selected.DataContext, selectedSource) && ReadClipboard() == sentinel, "selection did not replace the clipboard or row owner");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, primary, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, primary, PhysicalKey.C, "c");
            WaitFor(() => ReadClipboard() == "newCount", "actual physical copy preserves the exact native selected source identifier");
            Require(SnapshotUnchanged(), "actual selection and copy do not edit, submit or change Git/source rows");
            Console.WriteLine("native diff TypeScript syntax preflight: actual two complete independent literal sides and identical plain peer, exact shaped caret geometry, deletion/addition ink, physical copy and Git/session unchanged");
            if (codeRows.Select((row, i) => actual[i].All(color => color == DefaultInk(row))).All(value => value))
                throw new InvalidOperationException("native diff TypeScript syntax red: mounted complete TypeScript diff has only ordinary foreground");

            var dark = codeRows[0].ActualThemeVariant == ThemeVariant.Dark;
            var keyword = Color.FromUInt32(dark ? 0xffff7b72u : 0xffa40e26u);
            var number = Color.FromUInt32(dark ? 0xffffa657u : 0xff953800u);
            var comment = Color.FromUInt32(dark ? 0xff9da7b1u : 0xff57606au);
            var quoted = Color.FromUInt32(dark ? 0xffa5d6ffu : 0xff0a3069u);
            Require(SpanInk(0, "const", keyword) && SpanInk(0, "42", number) &&
                actual[1].All(color => color == comment) && actual[2].All(color => color == comment) &&
                SpanInk(3, "*/", comment) && SpanInk(3, "const", keyword) && SpanInk(3, "7", number) &&
                SpanInk(4, "'old-sample'", quoted) &&
                SpanInk(5, "const", keyword) && SpanInk(5, "84", number) &&
                SpanInk(6, "'new-sample'", quoted) && actual[7].All(color => color == comment) &&
                actual[8].All(color => color == comment) && SpanInk(9, "*/", comment) &&
                SpanInk(9, "const", keyword) && SpanInk(9, "9", number),
                "actual shaped native old and new sides have distinct multiline comment state, resumed keyword, number and string ink using the current theme");
            // Native edge clicks retain this selection even on the original
            // ordinary SelectableTextBlock. Keep that real gesture and verify
            // it; collapse by physically clicking outside the selected range.
            var caret = Caret(selected, 6);
            Require(window.InputHitTest(caret) is Visual edgeHit &&
                (ReferenceEquals(edgeHit, selected) || selected.IsVisualAncestorOf(edgeHit)),
                "the actual original selection edge click owns the same native row");
            window.MouseMove(caret); window.MouseDown(caret, MouseButton.Left); window.MouseUp(caret, MouseButton.Left); Pump(100);
            Require(selected.IsFocused && ReferenceEquals(selected.DataContext, selectedSource) &&
                selected.SelectionStart == 6 && selected.SelectionEnd == 14 && selected.SelectedText == "newCount" &&
                ReadClipboard() == "newCount" && SnapshotUnchanged(),
                "the native edge click retains the exact original selection and source, as in the ordinary native baseline");
            var outside = Caret(selected, 2);
            Require(window.InputHitTest(outside) is Visual outsideHit &&
                (ReferenceEquals(outsideHit, selected) || selected.IsVisualAncestorOf(outsideHit)),
                "the actual unselected caret outside the original range owns the same native row");
            window.MouseMove(outside); window.MouseDown(outside, MouseButton.Left); window.MouseUp(outside, MouseButton.Left); Pump(100);
            WaitFor(() => selected.IsFocused && ReferenceEquals(selected.DataContext, selectedSource) &&
                selected.SelectionStart == 2 && selected.SelectionEnd == 2 && selected.SelectedText.Length == 0 &&
                Ink(selected).Take(5).All(color => color == keyword),
                "the native outside-range click collapses the selection at the actual caret and restores exact syntax foreground");
            Require(ReadClipboard() == "newCount" && SnapshotUnchanged(),
                "the native collapse leaves the copied identifier and original source/session/Git untouched");
            BringNear(plainRows[0]);
            Require(plainRows.All(row => Ink(row).All(color => color == DefaultInk(row))) &&
                SameMetrics(plainRows, codeRows) && plainGrids.Select(RowBackground).SequenceEqual(codeGrids.Select(RowBackground)) &&
                SnapshotUnchanged() && ReadClipboard() == "newCount",
                "identical unsupported peer remains uncolored; literal geometry, diff background, actual copy and Git/session stay unchanged");
            Console.WriteLine("native diff TypeScript syntax accepted: actual independent old/new keyword/number/string and multiline comment run ink, identical literal geometry and diff background, native physical copy and plain peer unchanged");

            bool SpanInk(int row, string token, Color expected)
            {
                var offset = codeRows[row].Text!.IndexOf(token, StringComparison.Ordinal);
                return offset >= 0 && actual[row].Skip(offset).Take(token.Length).SequenceEqual(Enumerable.Repeat(expected, token.Length));
            }
            StackPanel? FilePanel(DiffFileGroupViewModel file) => outer.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(control =>
                control.Name == "DiffChangeFileRow" && ReferenceEquals(control.DataContext, file) && control.IsAttachedToVisualTree());
            Button Disclosure(DiffFileGroupViewModel file) => FilePanel(file)!.GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) && ReferenceEquals(button.CommandParameter, file));
            Grid[] Grids(DiffFileGroupViewModel file) => FilePanel(file)?.GetVisualDescendants().OfType<Grid>()
                .Where(grid => grid.Name == "DiffChangeLineRow" && grid.IsAttachedToVisualTree() && grid.IsEffectivelyVisible &&
                    grid.DataContext is DiffLine).OrderBy(grid => grid.TranslatePoint(default, outer)?.Y).ToArray() ?? [];
            static SelectableTextBlock TextRow(Grid grid) => grid.Children.OfType<SelectableTextBlock>().Single(row => Grid.GetColumn(row) == 2);
            bool Ready(DiffFileGroupViewModel file) => file.IsExpanded && Grids(file) is { Length: 10 } grids &&
                grids.All(grid => grid.IsArrangeValid && TextRow(grid) is { IsArrangeValid: true } text &&
                    text.Bounds.Width > 0 && text.Bounds.Height > 0 && text.TextLayout.TextLines.Count > 0);
            void BringNear(Control control)
            {
                control.BringIntoView(); Pump(100);
                WaitFor(() => control.TranslatePoint(default, outer) is { } point && point.Y >= -1 &&
                    point.Y + control.Bounds.Height <= outer.Viewport.Height + 1,
                    "the real mounted native row is physically within the current viewport");
            }
            void Press(Control control)
            {
                BringNear(control);
                Point at = default;
                WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsArrangeValid &&
                    control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                    window.InputHitTest(at = Center(control, window)) is Visual target &&
                    (target == control || control.IsVisualAncestorOf(target)), "actual local mounted control owns pointer hit");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(100);
            }
            Point Caret(SelectableTextBlock text, int indexAt)
            {
                var caret = text.TextLayout.HitTestTextPosition(indexAt);
                return text.TranslatePoint(new Point(text.Padding.Left + caret.Left + .5,
                    text.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached actual selection.");
            }
            string? ReadClipboard() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            bool SnapshotUnchanged() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.SequenceEqual(files) &&
                plain.Lines.Count == plainRaw.Length && plain.Lines.Zip(plainRaw).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                code.Lines.Count == codeRaw.Length && code.Lines.Zip(codeRaw).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                GitUnchanged();
            bool GitUnchanged() => paths.Select((path, i) => File.ReadAllBytes(Path.Combine(checkout, path)).SequenceEqual(original[i])).All(x => x) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile is null &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.ReadComposerQueue().Count == 0 && Git("rev-parse", "HEAD") == head &&
                Git("ls-files", "--stage") == index && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                !File.Exists(Path.Combine(checkout, ".git", "FETCH_HEAD"));
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static Color DefaultInk(SelectableTextBlock row) => (row.Foreground as ISolidColorBrush)?.Color ??
            throw new InvalidOperationException("Expected ordinary native foreground.");
        static Color RowBackground(Grid grid)
        {
            var visible = grid.Children.OfType<Border>().Single(border =>
                border.IsEffectivelyVisible && Grid.GetColumnSpan(border) == 3);
            return (visible.Background as ISolidColorBrush)?.Color ??
                throw new InvalidOperationException("Expected original actual diff background ink.");
        }
        static Color[] Ink(SelectableTextBlock row)
        {
            var runs = row.TextLayout.TextLines.SelectMany(line => line.TextRuns)
                .Where(run => run.Text.Length > 0).ToArray();
            Require(string.Concat(runs.Select(run => run.Text.ToString())) == row.Text,
                "actual shaped text runs preserve exact native logical source offsets");
            return runs.SelectMany(run => Enumerable.Repeat(
                (run.Properties?.ForegroundBrush as ISolidColorBrush)?.Color ??
                    throw new InvalidOperationException("Missing actual shaped run ink."), run.Text.Length)).ToArray();
        }
        static bool SameMetrics(SelectableTextBlock[] a, SelectableTextBlock[] b)
        {
            static bool Near(double first, double second) => Math.Abs(first - second) < .5;
            return a.Length == b.Length && a.Zip(b).All(pair =>
            {
                var first = pair.First; var second = pair.Second;
                var x = first.TextLayout; var y = second.TextLayout;
                return first.Text == second.Text && first.TextWrapping == second.TextWrapping &&
                    Near(first.Bounds.Height, second.Bounds.Height) && Near(x.Height, y.Height) &&
                    Near(x.WidthIncludingTrailingWhitespace, y.WidthIncludingTrailingWhitespace) &&
                    Near(x.Baseline, y.Baseline) && x.TextLines.Count == y.TextLines.Count &&
                    Enumerable.Range(0, first.Text!.Length + 1).All(offset =>
                    {
                        var p = x.HitTestTextPosition(offset); var q = y.HitTestTextPosition(offset);
                        return Near(p.X, q.X) && Near(p.Y, q.Y) && Near(p.Width, q.Width) && Near(p.Height, q.Height);
                    });
            });
        }
        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = checkout, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var key in info.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable local Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }
    }
}
