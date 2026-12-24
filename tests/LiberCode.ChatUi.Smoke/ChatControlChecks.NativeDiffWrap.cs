using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Product-quality native gap: frozen T3 DiffPanel.tsx:1753-1764,2031
    // permits wrap / horizontal scroll. This witness is ordinary current local
    // unified Changes only, not provider/PR/split/checkpoint or ledger parity.
    internal static void NativeDiffWrap()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-diff-wrap-fixture", draft = "Preserve exact unsent draft.";
        const string anchor = "const anchorWitness = 50;";
        var longLine = "const longValue = '" + string.Concat(Enumerable.Repeat("alpha bravo charlie ", 38)) + "';";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var path = Path.Combine(checkout, "alpha.ts");
        Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }.All(key => Environment.GetEnvironmentVariable(key) is null),
            "exact isolated local Git fixture has no credential/update/outbound protocol");
        Git("init", "-qb", "main");
        Git("config", "user.name", "Fixture");
        Git("config", "user.email", "fixture@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.autocrlf", "false");
        Git("config", "core.hooksPath", Path.Combine(checkout, ".git", "no-hooks"));
        File.WriteAllText(path, string.Join('\n', Enumerable.Range(1, 100).Select(i => $"const prior_{i} = {i};")) + "\n");
        Git("add", "--", "alpha.ts");
        Git("commit", "-qm", "fixture base");
        var head = Git("rev-parse", "HEAD");
        var index = Git("ls-files", "--stage");
        File.WriteAllText(path, string.Join('\n', Enumerable.Range(1, 100).Select(i => i switch
        {
            5 or 52 => longLine, 50 => anchor, _ => $"const changed_{i} = {i};"
        })) + "\n");
        var original = File.ReadAllBytes(path);
        var patch = Git("diff", "--no-ext-diff", "HEAD");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Local Changes wrapping", Selection);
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
                vm.InspectorDiffFiles.Count == 1 && vm.InspectorDiffFiles[0].RelativePath == "alpha.ts" &&
                vm.InspectorDiffFiles[0].Lines.Any(line => line.IsAddition && line.Number == "52" && line.Source == longLine),
                "actual owned local Changes has exact long tracked addition");
            var file = vm.InspectorDiffFiles.Single();
            if (!file.IsExpanded)
            {
                var disclosure = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.ToggleDiffFileExpandedCommand) && ReferenceEquals(b.CommandParameter, file));
                Press(disclosure);
            }
            var raw = file.Lines.ToArray();
            WaitFor(() => file.IsExpanded && file.AddedLines == 100 && file.RemovedLines == 100 &&
                Row(5)?.Text == longLine && Row(50)?.Text == anchor && Row(52)?.Text == longLine &&
                Row(5)!.Bounds.Height > Row(50)!.Bounds.Height * 2 && outer.Extent.Height - outer.Viewport.Height > 1000,
                "the actual ordinary loaded unified diff mounts exact raw rows, with a physically wrapped long line");
            Require(raw.Count(line => line.IsAddition) == 100 && raw.Count(line => line.IsRemoval) == 100 &&
                raw.All(line => line.CutNote is null) && file.FullVersions is null && vm.InspectorHunks is null &&
                Row(5)!.TextWrapping == TextWrapping.Wrap && Math.Abs(outer.Offset.X) < 1 && Unchanged(),
                "ordinary untruncated native unified diff has no full-version, hunk overlay or source/session mutation");
            var ordinaryHeight = Row(50)!.Bounds.Height;
            var wrappedHeight = Row(5)!.Bounds.Height;
            var anchorRow = Row(50)!;
            outer.Offset = new Vector(0, outer.Offset.Y + RelativeY(anchorRow) - 8);
            WaitFor(() => Math.Abs(RelativeY(anchorRow) - 8) < 4, "actual outer viewport anchors the exact addition line 50");
            Pump(90);
            // Existing native selectable text receives a physical drag over
            // measured character carets. No injected selection or focus.
            var from = Caret(anchorRow, 6);
            var to = Caret(anchorRow, 19);
            Require(window.InputHitTest(from) is Visual hit && (hit == anchorRow || anchorRow.IsVisualAncestorOf(hit)),
                "the exact measured selected addition owns the physical pointer");
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => anchorRow.IsFocused && anchorRow.SelectedText == "anchorWitness" &&
                Math.Min(anchorRow.SelectionStart, anchorRow.SelectionEnd) == 6 &&
                Math.Max(anchorRow.SelectionStart, anchorRow.SelectionEnd) == 19,
                "actual pointer selection owns the exact literal substring");
            var originalY = RelativeY(anchorRow);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            const string sentinel = "clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Require(Math.Abs(originalY - 8) < 4 && Unchanged() && ReadClipboard() == sentinel,
                "actual source selection and reading anchor are settled without Git/session or clipboard side effects");
            Console.WriteLine("native diff wrap preflight: actual exact untruncated tracked unified addition wraps multiline, physical selected literal and outer addition 50 anchor, Git/draft unchanged");
            if (Toggle() is null)
                throw new InvalidOperationException("native diff wrap red: mounted ordinary local Changes has no diff word-wrap toggle");
            Press(Toggle()!);
            WaitFor(() => Row(5)?.TextWrapping == TextWrapping.NoWrap && Row(5)!.Bounds.Height < ordinaryHeight * 1.5 &&
                Row(52)?.TextWrapping == TextWrapping.NoWrap && Math.Abs(RelativeY(anchorRow) - originalY) < 5 &&
                ReferenceEquals(Row(50), anchorRow) && anchorRow.SelectedText == "anchorWitness",
                "physical no-wrap action uses one measured row and retains exact logical addition and selection");
            var inner = Row(52)!.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(s =>
                !ReferenceEquals(s, outer) && s.Viewport.Width > 0 && s.Extent.Width > s.Viewport.Width + 100);
            var bar = panel.GetVisualDescendants().OfType<ScrollBar>().SingleOrDefault(s =>
                s.Name == "InspectorDiffHorizontalBar" && s.IsEffectivelyVisible);
            Require(inner is not null && bar is not null && bar.Bounds.Width > 100 && bar.Maximum > 100 &&
                !outer.IsVisualAncestorOf(bar) && Row(5)!.Bounds.Height < wrappedHeight / 2 && Math.Abs(outer.Offset.X) < 1 &&
                Math.Abs(inner.Offset.X) < 1 && Math.Abs(bar.Value) < 1,
                "only current diff source has actual horizontal overflow and fixed accessible bar outside the outer reading viewport");
            var x = Row(52)!.TranslatePoint(default, outer)!.Value.X;
            var y = outer.Offset.Y;
            Thumb? thumb = null;
            Point start = default;
            WaitFor(() => (thumb = bar!.GetVisualDescendants().OfType<Thumb>().SingleOrDefault(t =>
                t.IsEffectivelyVisible && t.Bounds.Width > 0)) is not null &&
                window.InputHitTest(start = Center(thumb, window)) is Visual target &&
                (target == thumb || thumb.IsVisualAncestorOf(target)), "actual fixed horizontal thumb physically owns its hit point");
            var end = bar!.TranslatePoint(new Point(bar.Bounds.Width + 20, bar.Bounds.Height / 2), window)!.Value;
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left); Pump(120);
            WaitFor(() => inner!.Offset.X > 100 && Math.Abs(bar.Value - inner.Offset.X) < 2 &&
                Math.Abs(outer.Offset.Y - y) < 2 && Math.Abs(RelativeY(anchorRow) - originalY) < 5 &&
                Row(52)!.TranslatePoint(default, outer) is { } shifted && shifted.X < x - 100,
                "physical scrollbar drag pans actual diff text while retaining outer Y and logical reading anchor");
            Press(Toggle()!);
            WaitFor(() => Row(5)?.TextWrapping == TextWrapping.Wrap && Row(5)!.Bounds.Height > ordinaryHeight * 2 &&
                !bar.IsEffectivelyVisible && inner.Offset.X < 1 && Math.Abs(RelativeY(anchorRow) - originalY) < 5 &&
                ReferenceEquals(Row(50), anchorRow) && anchorRow.SelectedText == "anchorWitness",
                "rewrap restores native geometry, clears horizontal offset, retains original logical row and selection");
            Require(anchorRow.IsFocused && ReadClipboard() == sentinel, "presentation interactions do not replace clipboard or selected owner");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, primary, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, primary, PhysicalKey.C, "c");
            WaitFor(() => ReadClipboard() == "anchorWitness", "actual selected native diff text still copies exact literal");
            Require(Unchanged(), "wrap, scrollbar and copy do not edit, re-read into a different frame, submit, or mutate Git/draft");
            Console.WriteLine("native diff wrap accepted: actual owned unified long-line wrap toggle, fixed physical horizontal pan, exact logical reading anchor and selected literal copy retained, no Git/session mutation");

            SelectableTextBlock? Row(int number) => outer.GetVisualDescendants().OfType<Grid>().SingleOrDefault(grid =>
                grid.Name == "DiffChangeLineRow" && grid.IsAttachedToVisualTree() && grid.IsEffectivelyVisible &&
                grid.DataContext is DiffLine { IsAddition: true } line && line.Number == number.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                grid.GetVisualAncestors().OfType<StackPanel>().Any(p => p.Name == "DiffChangeFileRow" && ReferenceEquals(p.DataContext, file)))
                ?.Children.OfType<SelectableTextBlock>().SingleOrDefault();
            Button? Toggle() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.Name == "InspectorDiffWrap" && b.IsAttachedToVisualTree() && b.IsEffectivelyVisible && b.Bounds.Width > 0 && b.Bounds.Height > 0);
            double RelativeY(Control row) => row.TranslatePoint(default, outer)?.Y ?? double.NaN;
            Point Caret(SelectableTextBlock row, int indexAt)
            {
                var caret = row.TextLayout.HitTestTextPosition(indexAt);
                return row.TranslatePoint(new Point(row.Padding.Left + caret.Left + .5,
                    row.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached diff selection.");
            }
            string? ReadClipboard() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Press(Control control)
            {
                Point at = default;
                WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsArrangeValid &&
                    control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                    window.InputHitTest(at = Center(control, window)) is Visual target &&
                    (target == control || control.IsVisualAncestorOf(target)), "physical pointer owns actual mounted diff control");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(100);
            }
            bool Unchanged() => File.ReadAllBytes(path).SequenceEqual(original) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.IsDiffTab && !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Count == 1 && ReferenceEquals(vm.InspectorDiffFiles[0], file) &&
                file.Lines.Count == raw.Length && file.Lines.Zip(raw).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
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
