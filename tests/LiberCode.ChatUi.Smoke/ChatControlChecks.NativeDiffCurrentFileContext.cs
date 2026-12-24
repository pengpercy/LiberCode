using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 DiffPanel.tsx:2035 and StyledDiffCodeView.tsx:98-114
    // keep the current file context visible while reading long changes.
    // This native witness is only the passive local toolbar context, not
    // a browser sticky editable header or hosted/PR/other platform parity.
    internal static void NativeDiffCurrentFileContext()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-diff-current-file", draft = "Preserve exact unsent reading draft.";
        const string firstPath = "first/shared.ts", secondPath = "second/shared.ts";
        string[] paths = [firstPath, secondPath];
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
        foreach (var path in paths)
        {
            var full = Path.Combine(checkout, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, string.Join('\n', Enumerable.Range(1, 80)
                .Select(i => $"const anchorWitnessOld_{i} = {i};")) + "\n");
        }
        Git("add", "--", ".");
        Git("commit", "-qm", "fixture base");
        var head = Git("rev-parse", "HEAD");
        var index = Git("ls-files", "--stage");
        foreach (var path in paths)
            File.WriteAllText(Path.Combine(checkout, path), string.Join('\n', Enumerable.Range(1, 80)
                .Select(i => $"const anchorWitnessNew_{i} = {i + 100};")) + "\n");
        var original = paths.Select(path => File.ReadAllBytes(Path.Combine(checkout, path))).ToArray();
        var patch = Git("diff", "--no-ext-diff", "HEAD");
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout);
        var thread = store.CreateThread(project, "Fixture", "Local Changes path context", Selection);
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
                vm.InspectorDiffFiles.Select(row => row.RelativePath).SequenceEqual(paths),
                "actual current ordinary local Changes contains the exact two tracked paths with the same basename");
            var first = vm.InspectorDiffFiles.Single(file => file.RelativePath == firstPath);
            var second = vm.InspectorDiffFiles.Single(file => file.RelativePath == secondPath);
            WaitFor(() => FilePanelOrNull(first) is not null && FilePanelOrNull(second) is not null,
                "both exact native file containers have mounted before geometry checks");
            if (!first.IsExpanded) Press(Disclosure(first));
            WaitFor(() => first.IsExpanded && first.AddedLines == 80 && first.RemovedLines == 80 &&
                second.AddedLines == 80 && second.RemovedLines == 80 && first.Lines.All(line => line.CutNote is null) &&
                second.Lines.All(line => line.CutNote is null) && HeaderTop(first) >= -3 && HeaderBottom(first) <= outer.Viewport.Height - 4 &&
                HeaderBottom(first) > 10 && HeaderTop(second) > outer.Viewport.Height + 100 &&
                VisibleSelectionRow(first) is not null && outer.Viewport.Height > 200,
                "the actual first file header and long complete body are visible; second exact peer starts below viewport");
            Require(first.FullVersions is null && second.FullVersions is null && vm.InspectorHunks is null &&
                outer.Offset.Y < 5 && GitUnchanged(), "ordinary exact unified snapshot, no hunk/full versions or Git/session mutation");
            var originalFiles = vm.InspectorDiffFiles.ToArray();
            var rawFirst = first.Lines.ToArray();
            var rawSecond = second.Lines.ToArray();
            var viewportHeight = outer.Viewport.Height;
            var viewportY = outer.Bounds.Y;
            var header = Header(first);
            var row = VisibleSelectionRow(first)!;
            var selectedViewData = row.DataContext;
            var from = Caret(row, 6);
            var to = Caret(row, 19);
            Require(window.InputHitTest(from) is Visual hit && (hit == row || row.IsVisualAncestorOf(hit)),
                "actual measured native diff text owns physical pointer selection");
            window.MouseMove(from);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(to, RawInputModifiers.LeftMouseButton);
            window.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            WaitFor(() => row.IsFocused && row.SelectedText == "anchorWitness" &&
                Math.Min(row.SelectionStart, row.SelectionEnd) == 6 && Math.Max(row.SelectionStart, row.SelectionEnd) == 19,
                "actual native selection owns exact literal before vertical scroll");
            var initialContext = Context();
            Require(initialContext is null || !initialContext.IsEffectivelyVisible || string.IsNullOrEmpty(initialContext.Text),
                "original header visibly names the file without a redundant passive toolbar label");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            const string sentinel = "isolated clipboard sentinel";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();

            var initialOffset = outer.Offset.Y;
            WheelUntil(() => HeaderBottom(first) < -4 && FileBottom(first) > outer.Viewport.Height + 20,
                -1, 12, "physical wheel moves the exact first header completely above the viewport");
            Require(outer.Offset.Y > initialOffset + 15 && ReferenceEquals(Header(first), header) &&
                HeaderBottom(first) < -4 && FileBottom(first) > outer.Viewport.Height + 20 &&
                HeaderTop(second) > outer.Viewport.Height && VisibleSelectionRow(first) is not null &&
                row.IsAttachedToVisualTree() && row.IsFocused && row.SelectedText == "anchorWitness" &&
                ReferenceEquals(row.DataContext, selectedViewData) && RelativeY(row) >= 4 &&
                RelativeY(row) + row.Bounds.Height < outer.Viewport.Height - 2 &&
                ViewportUnchanged() && SnapshotUnchanged() && ReadClipboard() == sentinel,
                "real local wheel exposes first body with original selected visible row, no viewport/Git/session/clipboard mutation");
            Console.WriteLine("native diff current file context preflight: actual two exact same-basename files, physical wheel past first mounted header, visible selected literal and unchanged viewport/Git/session");
            if (Context() is null)
                throw new InvalidOperationException("native diff current file context red: mounted ordinary local Changes loses current file identity after its header leaves the viewport");

            WaitFor(() => Shows(firstPath), "the actual passive toolbar identifies the full exact first path");
            var tag = Context()!;
            var selectedY = RelativeY(row);
            var selectedOffset = outer.Offset.Y;
            Require(ViewportUnchanged() && !outer.IsVisualAncestorOf(tag) && !tag.Focusable &&
                tag.TranslatePoint(default, window) is { } tagPoint &&
                outer.TranslatePoint(default, window) is { } outerPoint &&
                tagPoint.Y + tag.Bounds.Height <= outerPoint.Y + 1 &&
                row.IsFocused && row.SelectedText == "anchorWitness" && SnapshotUnchanged(),
                "the fixed read-only label is above the existing viewport, never overlays content, focuses or changes source");
            Pump(120);
            Require(Math.Abs(outer.Offset.Y - selectedOffset) < 1 && Math.Abs(RelativeY(row) - selectedY) < 1 &&
                row.SelectedText == "anchorWitness" && ReadClipboard() == sentinel,
                "the passive label updates do not reposition the reading anchor or selection");
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.C, primary, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, primary, PhysicalKey.C, "c");
            WaitFor(() => ReadClipboard() == "anchorWitness", "actual original selection still copies exact literal");

            WheelUntil(() => HeaderTop(second) >= 0 && HeaderTop(second) + Header(second).Bounds.Height / 2 < outer.Viewport.Height - 4,
                -5, 55, "physical scroll reaches the second same-basename file header");
            if (!second.IsExpanded) Press(Disclosure(second));
            WaitFor(() => second.IsExpanded && FileBottom(second) > HeaderBottom(second) + outer.Viewport.Height + 100,
                "actual second file's ordinary long body is expanded");
            WheelUntil(() => HeaderBottom(second) < -4 && FileBottom(second) > 100,
                -2, 45, "actual wheel passes the second file header");
            WaitFor(() => Shows(secondPath), "passive current context changes to the second exact path, never the identical basename peer");
            Require(ReferenceEquals(Context(), tag) && ViewportUnchanged() && SnapshotUnchanged(),
                "same fixed mounted label changes only file context, not visual reading height or Git/session");

            vm.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => vm.IsFilesTab && !tag.IsEffectivelyVisible && string.IsNullOrEmpty(tag.Text),
                "leaving Changes retires the passive exact current-file context");
            Require(GitUnchanged(), "leaving the tab does not mutate Git or session");
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => vm.IsDiffTab && !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Select(file => file.RelativePath).SequenceEqual(paths),
                "the same local Changes route is reopened");
            first = vm.InspectorDiffFiles.Single(file => file.RelativePath == firstPath);
            WaitFor(() => FilePanelOrNull(first) is not null && outer.Viewport.Height > 200,
                "the exact reopened file container and real viewport are mounted");
            WheelUntil(() => outer.Offset.Y < 5 && HeaderTop(first) >= -4 && HeaderBottom(first) > 10,
                8, 70, "actual wheel returns to the first visible original file header");
            WaitFor(() => Context() is { Text: null or "" } && !Context()!.IsEffectivelyVisible,
                "the visible original header needs no passive duplicate file context");
            Require(ViewportUnchanged() && GitUnchanged(), "returning to the header retains native viewport geometry and all Git/session bytes");
            Console.WriteLine("native diff current file context accepted: actual wheel context exact first and peer paths, passive fixed toolbar and selection retained, other tab and visible header clear, Git unchanged");

            StackPanel? FilePanelOrNull(DiffFileGroupViewModel file) => outer.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(control =>
                control.Name == "DiffChangeFileRow" && ReferenceEquals(control.DataContext, file) && control.IsAttachedToVisualTree());
            StackPanel FilePanel(DiffFileGroupViewModel file) => FilePanelOrNull(file)
                ?? throw new InvalidOperationException("Exact expected native diff file container is not mounted.");
            Border Header(DiffFileGroupViewModel file) => FilePanel(file).Children.OfType<Border>().First();
            Button Disclosure(DiffFileGroupViewModel file) => Header(file).GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand) && ReferenceEquals(button.CommandParameter, file));
            TextBlock? Context() => panel.FindControl<TextBlock>("InspectorDiffCurrentFileContext");
            bool Shows(string path) => Context() is { } context && context.IsAttachedToVisualTree() &&
                context.IsEffectivelyVisible && context.Bounds.Width > 25 && context.Bounds.Height > 0 &&
                context.Text == path && Equals(ToolTip.GetTip(context), path) &&
                AutomationProperties.GetName(context) is { Length: > 0 } label && label.Contains(path, StringComparison.Ordinal);
            double RelativeY(Control control) => control.TranslatePoint(default, outer)?.Y ?? double.NaN;
            double HeaderTop(DiffFileGroupViewModel file) => RelativeY(Header(file));
            double HeaderBottom(DiffFileGroupViewModel file) => HeaderTop(file) + Header(file).Bounds.Height;
            double FileBottom(DiffFileGroupViewModel file) => RelativeY(FilePanel(file)) + FilePanel(file).Bounds.Height;
            SelectableTextBlock? VisibleSelectionRow(DiffFileGroupViewModel file) =>
                FilePanel(file).GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Where(text => text.IsAttachedToVisualTree() && text.IsEffectivelyVisible &&
                        text.Text?.StartsWith("const anchorWitness", StringComparison.Ordinal) == true &&
                        RelativeY(text) >= outer.Viewport.Height * .55 &&
                        RelativeY(text) + text.Bounds.Height <= outer.Viewport.Height * .85)
                    .OrderBy(text => Math.Abs(RelativeY(text) - outer.Viewport.Height * .68)).FirstOrDefault();
            Point Caret(SelectableTextBlock text, int indexAt)
            {
                var caret = text.TextLayout.HitTestTextPosition(indexAt);
                return text.TranslatePoint(new Point(text.Padding.Left + caret.Left + .5,
                    text.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached actual selection.");
            }
            bool ViewportUnchanged() => Math.Abs(outer.Viewport.Height - viewportHeight) < 1 &&
                Math.Abs(outer.Bounds.Y - viewportY) < 1;
            bool SnapshotUnchanged() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.SequenceEqual(originalFiles) &&
                first.Lines.Count == rawFirst.Length && first.Lines.Zip(rawFirst).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                second.Lines.Count == rawSecond.Length && second.Lines.Zip(rawSecond).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                GitUnchanged();
            bool GitUnchanged() => paths.Select((path, i) => File.ReadAllBytes(Path.Combine(checkout, path)).SequenceEqual(original[i])).All(x => x) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveInspectorFile is null &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                observer.ReadComposerQueue().Count == 0 && Git("rev-parse", "HEAD") == head &&
                Git("ls-files", "--stage") == index && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                !File.Exists(Path.Combine(checkout, ".git", "FETCH_HEAD"));
            string? ReadClipboard() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Press(Control control)
            {
                Point at = default;
                WaitFor(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsArrangeValid &&
                    control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                    window.InputHitTest(at = Center(control, window)) is Visual target &&
                    (target == control || control.IsVisualAncestorOf(target)), "actual local mounted control has physical hit ownership");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(100);
            }
            void WheelUntil(Func<bool> ready, double delta, int maximum, string message)
            {
                for (var attempt = 0; attempt < maximum && !ready(); attempt++)
                {
                    var point = outer.TranslatePoint(new Point(outer.Viewport.Width * .68, outer.Viewport.Height * .4), window)
                        ?? throw new InvalidOperationException("actual diff viewport cannot translate wheel hit");
                    Require(window.InputHitTest(point) is Visual target &&
                        (ReferenceEquals(target, outer) || outer.IsVisualAncestorOf(target)),
                        "physical wheel hit remains inside actual outer Changes viewport");
                    window.MouseMove(point);
                    window.MouseWheel(point, new Vector(0, delta), RawInputModifiers.None);
                    Pump(85);
                }
                WaitFor(ready, message);
            }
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
