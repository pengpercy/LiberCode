using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffWordMark()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-diff-word-mark", draft = "Keep exact unsent review draft.";
        const string smallPath = "alpha.txt", largePath = "beta.txt";
        const string oldLiteral = "label: \"before\" remains", newLiteral = "label: \"after\" remains";
        string[] paths = [smallPath, largePath];
        string[] before = ["start", oldLiteral, "context one", "context two", "context three", "finish"];
        string[] after = ["start", newLiteral, "context one", "context two", "inserted literal", "context three", "finish"];
        string[] manyBefore = Enumerable.Range(0, 70).Select(i => $"item {i:D3} = first value;").ToArray();
        string[] manyAfter = Enumerable.Range(0, 70).Select(i => $"item {i:D3} = second value;").ToArray();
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
        Write(smallPath, before); Write(largePath, manyBefore);
        Git("add", "--", ".");
        Git("commit", "-qm", "fixture base");
        var head = Git("rev-parse", "HEAD");
        var index = Git("ls-files", "--stage");
        Write(smallPath, after); Write(largePath, manyAfter);
        var original = paths.Select(path => File.ReadAllBytes(Path.Combine(checkout, path))).ToArray();
        var patch = Git("diff", "--no-ext-diff", "HEAD");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Review native changed portions", Selection);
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
                vm.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual(paths), "actual local Changes contains both exact text paths");
            var small = vm.InspectorDiffFiles.Single(file => file.RelativePath == smallPath);
            var large = vm.InspectorDiffFiles.Single(file => file.RelativePath == largePath);
            var smallRaw = small.Lines.ToArray();
            var largeRaw = large.Lines.ToArray();
            Require(small.Status == "M" && large.Status == "M" && small.AddedLines == 2 && small.RemovedLines == 1 &&
                smallRaw.Length == 8 && large.AddedLines == 70 && large.RemovedLines == 70 && largeRaw.Length == 140 &&
                largeRaw.Take(70).Select(row => row.Source).SequenceEqual(manyBefore) &&
                largeRaw.Skip(70).Select(row => row.Source).SequenceEqual(manyAfter) &&
                smallRaw.All(row => row.CutNote is null) && largeRaw.All(row => row.CutNote is null) && GitUnchanged(),
                "actual complete local diff has exact independent before/after sides, pure insertion, context, and all 140 bounded native rows");
            Open(small, 8);
            var oldRow = Text(small, oldLiteral);
            var newRow = Text(small, newLiteral);
            var context = Text(small, "context one");
            var insertion = Text(small, "inserted literal");
            var dark = oldRow.ActualThemeVariant == ThemeVariant.Dark;
            var removeColor = dark ? new SKColor(0x79, 0x3e, 0x43) : new SKColor(0xf6, 0xb5, 0xb5);
            var addColor = dark ? new SKColor(0x37, 0x5f, 0x40) : new SKColor(0xa8, 0xe5, 0xb2);
            var oldMarked = Painted(oldRow, oldLiteral.IndexOf("before", StringComparison.Ordinal), 6, removeColor);
            var newMarked = Painted(newRow, newLiteral.IndexOf("after", StringComparison.Ordinal), 5, addColor);
            Require(Painted(context, 0, context.Text!.Length, removeColor) == 0 &&
                Painted(context, 0, context.Text!.Length, addColor) == 0 &&
                Painted(insertion, 0, insertion.Text!.Length, addColor) == 0 &&
                Painted(oldRow, 0, 5, removeColor) == 0 && Painted(newRow, 0, 5, addColor) == 0 &&
                Painted(oldRow, oldLiteral.Length - 7, 7, removeColor) == 0 &&
                Painted(newRow, newLiteral.Length - 7, 7, addColor) == 0,
                "unchanged literal prefixes/suffixes, ordinary context and pure addition do not receive changed-word ink");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            clipboard.SetTextAsync("fixture sentinel").GetAwaiter().GetResult();
            BringNear(newRow);
            var from = Caret(newRow, newLiteral.IndexOf("after", StringComparison.Ordinal));
            var to = Caret(newRow, newLiteral.IndexOf("after", StringComparison.Ordinal) + 5);
            Require(window.InputHitTest(from) is Visual hit && (hit == newRow || newRow.IsVisualAncestorOf(hit)),
                "actual native selectable literal owns physical pointer hit");
            window.MouseMove(from); window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton); window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => newRow.IsFocused && newRow.SelectedText == "after", "actual changed-span physical selection retains exact native text");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, primary, PhysicalKey.C, "c"); window.KeyRelease(Key.C, primary, PhysicalKey.C, "c");
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "after", "actual native copy contains raw source only");
            Require(GitUnchanged(), "raw physical selection/copy leaves original Git and draft unchanged");
            Console.WriteLine("native diff word mark preflight: actual complete local patch, exact literal rows and context/pure-add negatives, physical raw selection and copy, Git/session untouched");
            if (oldMarked == 0 && newMarked == 0)
                throw new InvalidOperationException("native diff word mark red: actual paired changed portions show no distinct background pixels");
            Require(oldMarked > 10 && newMarked > 10, "both actual old/new changed spans paint their current themed background across real glyph bounds");

            Press(FilePanel(small)!.GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) && ReferenceEquals(button.CommandParameter, small)));
            WaitFor(() => !small.IsExpanded && !oldRow.IsEffectivelyVisible, "collapsed original marked row is retired from visible ownership");
            Open(small, 8);
            Require(Painted(Text(small, oldLiteral), oldLiteral.IndexOf("before", StringComparison.Ordinal), 6, removeColor) > 10,
                "fresh expanded exact file row restores its own mark");
            Open(large, 140);
            var first = Text(large, manyBefore[0]);
            var lastMarked = Text(large, manyBefore[63]);
            var firstFallback = Text(large, manyBefore[64]);
            var lastFallback = Text(large, manyAfter[69]);
            Require(Painted(first, first.Text!.IndexOf("first", StringComparison.Ordinal), 5, removeColor) > 10 &&
                Painted(lastMarked, lastMarked.Text!.IndexOf("first", StringComparison.Ordinal), 5, removeColor) > 10 &&
                Painted(firstFallback, firstFallback.Text!.IndexOf("first", StringComparison.Ordinal), 5, removeColor) == 0 &&
                Painted(lastFallback, lastFallback.Text!.IndexOf("second", StringComparison.Ordinal), 6, addColor) == 0,
                "actual visible rows before pair cap receive ink, rows beyond cap remain ordinary");
            Require(large.Lines.Zip(largeRaw).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                small.Lines.Zip(smallRaw).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                large.Lines.Count == 140 && small.Lines.Count == 8 && large.AddedLines == 70 && large.RemovedLines == 70 &&
                Grids(large).Length == 140 && GitUnchanged() &&
                clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "after",
                "bounded marker work retains every admitted mounted line, raw source, counts, clipboard and Git/session");
            Console.WriteLine("native diff word mark accepted: exact themed old/new pixels, untouched context/pure-add and prefix/suffix, physical raw copy, 64-pair bound with all 140 admitted rows preserved");

            void Open(DiffFileGroupViewModel file, int count)
            {
                WaitFor(() => FilePanel(file) is not null, "native file container mounted");
                if (!file.IsExpanded) Press(FilePanel(file)!.GetVisualDescendants().OfType<Button>().Single(button =>
                    ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) && ReferenceEquals(button.CommandParameter, file)));
                WaitFor(() => file.IsExpanded && Grids(file).Length == count &&
                    Grids(file).All(grid => grid.IsArrangeValid && Row(grid) is { IsArrangeValid: true } row &&
                        row.Bounds.Width > 0 && row.Bounds.Height > 0 && row.TextLayout.TextLines.Count > 0),
                    "actual native diff rows mounted and arranged");
            }
            StackPanel? FilePanel(DiffFileGroupViewModel file) => outer.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(control =>
                control.Name == "DiffChangeFileRow" && ReferenceEquals(control.DataContext, file) && control.IsAttachedToVisualTree());
            Grid[] Grids(DiffFileGroupViewModel file) => FilePanel(file)?.GetVisualDescendants().OfType<Grid>()
                .Where(grid => grid.Name == "DiffChangeLineRow" && grid.IsAttachedToVisualTree() && grid.IsEffectivelyVisible &&
                    grid.DataContext is DiffLine).ToArray() ?? [];
            static SelectableTextBlock Row(Grid grid) => grid.Children.OfType<SelectableTextBlock>().Single(row => Grid.GetColumn(row) == 2);
            SelectableTextBlock Text(DiffFileGroupViewModel file, string literal) =>
                Row(Grids(file).Single(grid => grid.DataContext is DiffLine line && line.Source == literal));
            void BringNear(Control control)
            {
                control.BringIntoView(); Pump(100);
                WaitFor(() => control.TranslatePoint(default, outer) is { } point && point.Y >= -1 &&
                    point.Y + control.Bounds.Height <= outer.Viewport.Height + 1,
                    "actual native diff row is within the current viewport");
            }
            void Press(Control control)
            {
                BringNear(control);
                var at = Center(control, window);
                Require(window.InputHitTest(at) is Visual target && (target == control || control.IsVisualAncestorOf(target)),
                    "actual local mounted control owns pointer hit");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(100);
            }
            Point Caret(SelectableTextBlock row, int offset)
            {
                var caret = row.TextLayout.HitTestTextPosition(offset);
                return row.TranslatePoint(new Point(row.Padding.Left + caret.Left + .5,
                    row.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached actual selection.");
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
        void Write(string path, string[] rows) => File.WriteAllText(Path.Combine(checkout, path), string.Join('\n', rows) + "\n");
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
