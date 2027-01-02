using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Guard the adjacent ordinary mixed hunk whose exact capture starts at
    // line 7, not an independently known old/new lexical prefix. Neither
    // actual peer should infer omitted source or paint token ink.
    internal static void NativeDiffMixedOffset174()
    {
        const string project = "native-diff-mixed-offset174", draft = "Keep exact unsent review draft.";
        const string plainPath = "alpha.txt", codePath = "example.ts";
        string[] paths = [plainPath, codePath];
        string[] before = Enumerable.Range(1, 20).Select(i => $"const row{i} = {i};").ToArray();
        string[] after = before.ToArray();
        after[9] = "const row10 = 1010;";
        (string Marker, int Number)[] expectedRows = [
            (" ", 7), (" ", 8), (" ", 9), ("-", 10), ("+", 10),
            (" ", 11), (" ", 12), (" ", 13)
        ];
        var expectedMarkers = expectedRows.Select(row => row.Marker + row.Number).ToArray();
        var expectedLiteral = expectedRows.Select(row => (row.Marker == "-" ? before : after)[row.Number - 1]).ToArray();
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
        var thread = store.CreateThread(project, "Fixture", "Review offset literal TypeScript diff", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        vm.Settings.StopProviderBackgroundRefresh();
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
            Require(files.All(file => file.Status == "M" &&
                !file.IsBinary && file.FullVersions is null && file.PreviousPath is null &&
                file.IsNowExecutable is null && !file.IgnoreWhitespaceInPreview &&
                file.AddedLines == 1 && file.RemovedLines == 1 && file.Lines.Count == 8 &&
                file.Lines.Select(line => line.Marker + line.Number).SequenceEqual(expectedMarkers) &&
                file.Lines.Select(line => line.Source).SequenceEqual(expectedLiteral) &&
                file.Lines.All(line => line.CutNote is null && !line.HasMissingNewline && line.PreviousNumber is null) &&
                file.ReviewEntry.ReviewHunks is [{ FirstRow: 0, RowCount: 8 }] &&
                file.ReviewSourceRows.Count == 8 &&
                file.ReviewSourceRows.Select(line => line.Marker + line.LineNumber).SequenceEqual(expectedMarkers) &&
                file.ReviewSourceRows.Select(line => line.Content).SequenceEqual(expectedLiteral) &&
                file.ReviewSourceRows.All(line => line.MissingNewline == GitDiffMissingNewline.None)) &&
                vm.InspectorHunks is null && GitUnchanged(),
                "exact actual Git gives only a complete eight-row capture beginning at line 7, not the full twenty-line literals, without EOF or full versions");
            WaitFor(() => FilePanel(plain) is not null && FilePanel(code) is not null, "both exact native Changes file containers are mounted");
            if (!plain.IsExpanded) Press(Disclosure(plain));
            WaitFor(() => Ready(plain), "the exact unsupported text peer's actual native eight rows are painted");
            if (!code.IsExpanded) Press(Disclosure(code));
            WaitFor(() => Ready(code) && Ready(plain), "both complete independent literal diff sides are actually mounted and arranged");
            Require(files.All(file => vm.CanUseInspectorDiffWrapFile(file) && file.PresentedRows.Count == 8 &&
                file.PresentedRows.Zip(file.Lines).All(pair => ReferenceEquals(pair.First, pair.Second))),
                "both actual local mounted files own all original captured row references without an alternate presented frame");
            var plainGrids = Grids(plain);
            var codeGrids = Grids(code);
            var plainRows = plainGrids.Select(TextRow).ToArray();
            var codeRows = codeGrids.Select(TextRow).ToArray();
            Require(plainRows.Select(row => row.Text).SequenceEqual(expectedLiteral) &&
                codeRows.Select(row => row.Text).SequenceEqual(expectedLiteral) &&
                Grids(plain).Select(grid => (DiffLine)grid.DataContext!).Select(line => line.Marker + line.Number).SequenceEqual(expectedMarkers) &&
                Grids(code).Select(grid => (DiffLine)grid.DataContext!).Select(line => line.Marker + line.Number).SequenceEqual(expectedMarkers),
                "the actual mounted selectable literals have exact native row boundaries, markers and numbered independent replacement sides");
            Require(plainGrids.Zip(plainRaw).All(pair => ReferenceEquals(pair.First.DataContext, pair.Second)) &&
                codeGrids.Zip(codeRaw).All(pair => ReferenceEquals(pair.First.DataContext, pair.Second)),
                "mounted native grids preserve the exact same raw captured objects");
            Pump(200);
            var plainInk = plainRows.Select(Ink).ToArray();
            Require(plainRows.Select((row, i) => plainInk[i].All(color => color == DefaultInk(row))).All(value => value),
                "actual unsupported identical text peer keeps its ordinary native foreground");
            var plainBackground = plainGrids.Select(RowBackground).ToArray();
            var codeBackground = codeGrids.Select(RowBackground).ToArray();
            Require(plainBackground.SequenceEqual(codeBackground) && plainBackground[0] is null &&
                plainBackground[3] is not null && plainBackground[4] is not null &&
                plainBackground[3] != plainBackground[4] && plainBackground[1] is null && plainBackground[7] is null,
                "existing real deletion/addition background ink is unchanged between the code and text peers");
            Require(SameMetrics(plainRows, codeRows) && SnapshotUnchanged(),
                "the code and plain peers retain exact native wrap, shaped line, baseline and every caret hit-test geometry");
            var actual = codeRows.Select(Ink).ToArray();
            var dark = codeRows[0].ActualThemeVariant == ThemeVariant.Dark;
            var keyword = Color.FromUInt32(dark ? 0xffff7b72u : 0xffa40e26u);
            var plainPixels = Painted(plainRows[0], 0, 5, new SKColor(keyword.R, keyword.G, keyword.B, keyword.A));
            var codePixels = Painted(codeRows[0], 0, 5, new SKColor(keyword.R, keyword.G, keyword.B, keyword.A));
            Require(plainPixels == 0 && SnapshotUnchanged(),
                "actual unsupported plain peer has no keyword-colored pixels and sampling preserves source");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            const string sentinel = "isolated clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var selected = codeRows[4];
            var selectedSource = selected.DataContext;
            BringNear(selected);
            var from = Caret(selected, 6);
            var to = Caret(selected, 11);
            Require(window.InputHitTest(from) is Visual hit && (hit == selected || selected.IsVisualAncestorOf(hit)) &&
                window.InputHitTest(to) is Visual endHit && (endHit == selected || selected.IsVisualAncestorOf(endHit)),
                "actual measured native diff code row owns both physical text selection endpoints");
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => selected.IsFocused && selected.SelectedText == "row10" &&
                Math.Min(selected.SelectionStart, selected.SelectionEnd) == 6 && Math.Max(selected.SelectionStart, selected.SelectionEnd) == 11,
                "actual physical source selection has exact literal identifier and native range");
            Require(ReferenceEquals(selected.DataContext, selectedSource) && ReadClipboard() == sentinel,
                "selection did not replace clipboard or row owner");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            WaitFor(() => ReadClipboard() == "row10", "actual physical copy preserves exact selected source identifier");
            Require(SnapshotUnchanged(), "actual selection and copy do not edit, submit or change raw Git/source rows");
            Console.WriteLine($"Native diff mixed TypeScript 174 offset preflight: actual capture starts at line 7, exact eight rows with selected row10 physically copied; keyword pixels plain={plainPixels}; code={codePixels}; source unchanged.");
            Require(plainPixels == 0 && codePixels == 0 &&
                codeRows.Select((row, i) => actual[i].All(color => color == DefaultInk(row))).All(value => value) &&
                SnapshotUnchanged() && ReadClipboard() == "row10",
                "non-line1 mixed captured hunk must retain ordinary native foreground without inferring unavailable lexical prefix");
            Console.WriteLine("Native diff mixed TypeScript 174 offset accepted: actual non-line1 complete hunk stays uncolored, exact raw rows and physical copy unchanged.");
            StackPanel? FilePanel(DiffFileGroupViewModel file) => outer.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(control =>
                control.Name == "DiffChangeFileRow" && ReferenceEquals(control.DataContext, file) && control.IsAttachedToVisualTree());
            Button Disclosure(DiffFileGroupViewModel file) => FilePanel(file)!.GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) && ReferenceEquals(button.CommandParameter, file));
            Grid[] Grids(DiffFileGroupViewModel file) => FilePanel(file)?.GetVisualDescendants().OfType<Grid>()
                .Where(grid => grid.Name == "DiffChangeLineRow" && grid.IsAttachedToVisualTree() && grid.IsEffectivelyVisible &&
                    grid.DataContext is DiffLine).OrderBy(grid => grid.TranslatePoint(default, outer)?.Y).ToArray() ?? [];
            static SelectableTextBlock TextRow(Grid grid) => grid.Children.OfType<SelectableTextBlock>().Single(row => Grid.GetColumn(row) == 2);
            bool Ready(DiffFileGroupViewModel file) => file.IsExpanded && Grids(file) is { Length: 8 } grids &&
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
            int Painted(SelectableTextBlock row, int offset, int length, SKColor expected)
            {
                BringNear(row);
                window.MouseMove(new Point(10, 10)); Pump(100);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No rendered diff frame.");
                using var png = new MemoryStream();
                frame.Save(png, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(png.ToArray()) ?? throw new InvalidOperationException("No captured pixels.");
                var origin = row.TranslatePoint(new Point(row.Padding.Left, row.Padding.Top), window) ??
                    throw new InvalidOperationException("Detached marked row.");
                var sx = pixels.Width / window.ClientSize.Width;
                var sy = pixels.Height / window.ClientSize.Height;
                var count = 0;
                foreach (var rect in row.TextLayout.HitTestTextRange(offset, length))
                {
                    for (var y = (int)Math.Ceiling((origin.Y + rect.Top + 1) * sy);
                        y < (int)Math.Floor((origin.Y + rect.Bottom - 1) * sy); y++)
                    for (var x = (int)Math.Ceiling((origin.X + rect.Left + 1) * sx);
                        x < (int)Math.Floor((origin.X + rect.Right - 1) * sx); x++)
                    {
                        Require(x >= 0 && x < pixels.Width && y >= 0 && y < pixels.Height, "literal sample is within actual rendered frame");
                        if (pixels.GetPixel(x, y) == expected) count++;
                    }
                }
                return count;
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
            vm.CloseOrchestration();
        }

        static Color DefaultInk(SelectableTextBlock row) => (row.Foreground as ISolidColorBrush)?.Color ??
            throw new InvalidOperationException("Expected ordinary native foreground.");
        static Color? RowBackground(Grid grid)
        {
            var visible = grid.Children.OfType<Border>().SingleOrDefault(border =>
                border.IsEffectivelyVisible && Grid.GetColumnSpan(border) == 3);
            return visible is null ? null : (visible.Background as ISolidColorBrush)?.Color ??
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
