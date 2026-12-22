using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffFileJump()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-diff-file-jump-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            const string requested = "right/shared.txt";
            const string other = "left/shared.txt";
            var paths = Enumerable.Range(1, 22).Select(i => $"aaa/header-{i:00}.txt")
                .Concat([other, requested, "apps/server/main.ts", "apps/server/src/index.ts", "src/a/b/first.ts",
                    "src/c/d/second.ts", "tests/ui/chord.test.ts"])
                .Concat(Enumerable.Range(1, 22).Select(i => $"zzz/footer-{i:00}.txt")).ToArray();
            foreach (var path in paths)
            {
                var full = Path.Combine(fixture.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "base\n");
            }
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            foreach (var path in paths) File.AppendAllText(Path.Combine(fixture.FullName, path), "local edit\n");
            File.WriteAllText(Path.Combine(fixture.FullName, "apps/server/src/index.ts"), "one\ntwo\n");
            File.AppendAllText(Path.Combine(fixture.FullName, "apps/server/main.ts"), "more\nchanges\nhere\n");
            File.AppendAllText(Path.Combine(fixture.FullName, "src/c/d/second.ts"), "another\n");
            var patch = Git("diff", "--no-ext-diff", "HEAD");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the disposable local Git checkout is selected");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 740, Height = 390, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == paths.Length, "the actual Changes panel has the loaded Git files");
            var scroll = panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
            var chosen = vm.InspectorDiffFiles.Single(row => row.RelativePath == requested);
            var sameName = vm.InspectorDiffFiles.Single(row => row.RelativePath == other);
            Wait(() => Header(chosen).TranslatePoint(default, scroll) is { Y: > 230 }, "the exact target starts below the native viewport");
            Require(scroll.Offset.Y < 5 && !chosen.IsExpanded, "the initial viewport is near the top and the chosen file remains collapsed");
            var jump = panel.FindControl<Button>("DiffJumpToFile");
            Require(jump?.Flyout is Flyout, "the actual Changes toolbar offers a jump to changed file menu");
            var flyout = (Flyout)jump!.Flyout!;
            flyout.ShowAt(jump);
            var content = (Control)flyout.Content!;
            Button? item = null;
            Wait(() => (item = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                ReferenceEquals(button.DataContext, chosen) && AutomationProperties.GetName(button) == requested)) is not null,
                "the real native jump list exposes the exact chosen file path");
            // Frozen turnDiffTree.test.ts:51: only a chain of directories compacts.
            Grid? Row(string path) => content.GetVisualDescendants().OfType<Grid>().SingleOrDefault(grid =>
                grid.Name == "DiffJumpRow" && grid.IsEffectivelyVisible && AutomationProperties.GetName(grid) == path);
            bool Shows(string path, string caption, string added, string removed)
            {
                var text = Row(path)?.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
                    .Select(t => t.Text).ToArray();
                return text is not null && text.Contains(caption) && text.Contains(added) && text.Contains(removed);
            }
            Require(Shows("apps/server", "apps/server", "+6", "-1") && Row("apps") is null,
                "the native Changes navigator compacts single-child folders and sums visible Git changes");
            Require(Shows("apps/server/src", "src", "+2", "-1") && Shows("apps/server/main.ts", "main.ts", "+4", "-0") &&
                Shows("src", "src", "+3", "-0") && Shows("src/a/b", "a/b", "+1", "-0") &&
                Shows("src/c/d", "c/d", "+2", "-0") && Row("src/a") is null && Row("src/c") is null,
                "a branch or sibling file stops compaction, keeping distinct descendants and counts");
            Require(Row("apps/server/src")!.Margin.Left > Row("apps/server")!.Margin.Left &&
                Row("apps/server/src/index.ts")!.Margin.Left > Row("apps/server/src")!.Margin.Left &&
                Row("tests/ui") is not null, "nested files and directories are visibly indented");
            vm.HideDiffTestFiles = true;
            Wait(() => Row("tests/ui") is null && Row("tests/ui/chord.test.ts") is null && Row(requested) is not null,
                "hiding test files also removes the empty directory from the open navigator");
            item = content.GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.DataContext, chosen) && AutomationProperties.GetName(button) == requested);
            item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(() => !flyout.IsOpen && Header(chosen).TranslatePoint(default, scroll) is { Y: >= -2 and <= 6 },
                "choosing the exact loaded Git file brings its actual header to the top of Changes");
            Require(Header(sameName).TranslatePoint(default, scroll) is { Y: < -12 } && scroll.Offset.Y > 200 &&
                !chosen.IsExpanded && vm.IsDiffTab && vm.ActiveInspectorFile is null &&
                vm.InspectorDiffFiles.Contains(chosen) && vm.InspectorDiffFiles.Count == paths.Length,
                "the same basename in another folder is not selected and file opening, expansion and active view do not change");
            // Reopen using the real toolbar hit, then drive only native popup keys.
            scroll.Offset = default;
            Wait(() => scroll.Offset.Y < 5 && Header(chosen).TranslatePoint(default, scroll) is { Y: > 230 },
                "the second real navigator visit starts before both identical basenames");
            OpenFromToolbar();
            Button[] FileButtons() => content.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.DataContext is DiffFileGroupViewModel { IsShown: true }).ToArray();
            Wait(() => flyout.IsOpen && FileButtons().Length == paths.Length - 1,
                "the true toolbar click opens the existing visible, enabled file choices");
            var ordered = FileButtons();
            var first = ordered[0];
            Wait(() => first.IsFocused,
                "native Changes jump keyboard red: the physically opened navigator focuses its first available file row");
            Press(first, Key.Down, PhysicalKey.ArrowDown);
            Wait(() => ordered[1].IsFocused, "Down moves actual focus to the next enabled file in popup order");
            Press(ordered[1], Key.Up, PhysicalKey.ArrowUp);
            Wait(() => first.IsFocused, "Up moves actual focus back to the previous enabled file");
            var targetIndex = Array.FindIndex(ordered, button => ReferenceEquals(button.DataContext, chosen));
            var duplicateIndex = Array.FindIndex(ordered, button => ReferenceEquals(button.DataContext, sameName));
            Require(targetIndex > duplicateIndex && duplicateIndex >= 0, "the exact requested full path follows the other same-name file");
            for (var i = 1; i <= targetIndex; i++)
            {
                Press(ordered[i - 1], Key.Down, PhysicalKey.ArrowDown);
                var current = ordered[i];
                Wait(() => current.IsFocused, "physical Down focuses the exact popup row " + AutomationProperties.GetName(current));
            }
            Require(!ordered[duplicateIndex].IsFocused && AutomationProperties.GetName(ordered[targetIndex]) == requested,
                "arrow traversal owns the right full path, not the earlier identical basename");
            Press(ordered[targetIndex], Key.Enter, PhysicalKey.Enter);
            Wait(() => !flyout.IsOpen && Header(chosen).TranslatePoint(default, scroll) is { Y: >= -2 and <= 6 },
                "physical Enter activates the focused path and aligns its actual Changes header");
            Require(Header(sameName).TranslatePoint(default, scroll) is { Y: < -12 } && scroll.Offset.Y > 200 &&
                !chosen.IsExpanded && vm.IsDiffTab && vm.ActiveInspectorFile is null,
                "keyboard jumping keeps the other same name offscreen and does not open or expand a file");

            var beforeEscape = scroll.Offset;
            var selectedFileBeforeEscape = vm.ActiveInspectorFile;
            var disclosuresBeforeEscape = vm.InspectorDiffFiles.Select(file => (file.RelativePath, file.IsExpanded)).ToArray();
            OpenFromToolbar();
            Wait(() => flyout.IsOpen && FileButtons().FirstOrDefault() is { IsFocused: true },
                "reopening by real toolbar click focuses the first available popup row");
            Press(FileButtons()[0], Key.Escape, PhysicalKey.Escape);
            Wait(() => !flyout.IsOpen, "physical Escape dismisses the existing Changes navigator without selecting any row");
            Require(scroll.Offset == beforeEscape && vm.IsDiffTab && ReferenceEquals(vm.ActiveInspectorFile, selectedFileBeforeEscape) &&
                vm.InspectorDiffFiles.Select(file => (file.RelativePath, file.IsExpanded)).SequenceEqual(disclosuresBeforeEscape),
                "Escape leaves the exact Changes viewport, file selection, and all disclosures unchanged");

            // Bulk disclosure is local to the files the user can see. Keep the one
            // hidden test file expanded to make the old direction and mutation fail.
            var hideTests = panel.FindControl<ToggleButton>("HideDiffTestFilesToggle")!;
            var testRow = vm.InspectorDiffFiles.Single(row => row.RelativePath == "tests/ui/chord.test.ts");
            var bulk = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.CollapseAllDiffFilesCommand));
            Require(hideTests.IsChecked == true && !testRow.IsShown && vm.IsDiffTab,
                "the earlier real navigator check already hid the loaded test file");
            ClickPhysical(hideTests);
            Wait(() => hideTests.IsChecked == false && testRow.IsShown && Header(testRow).IsEffectivelyVisible,
                "the existing button physically restores the exact mounted test row");
            if (vm.InspectorDiffFiles.Any(row => row.IsExpanded)) ClickPhysical(bulk);
            Wait(() => vm.InspectorDiffFiles.All(row => !row.IsExpanded), "all actual file folds are initially closed");
            var testDisclosure = Header(testRow).GetVisualDescendants().OfType<Button>().Single(button =>
                ReferenceEquals(button.Command, vm.ToggleDiffFileExpandedCommand));
            testDisclosure.BringIntoView();
            ClickPhysical(testDisclosure);
            Wait(() => testRow.IsExpanded && vm.InspectorDiffFiles.Count(row => row.IsExpanded) == 1,
                "a real per-file action expands only the exact test file");
            ClickPhysical(hideTests);
            Wait(() => hideTests.IsChecked == true && !testRow.IsShown && testRow.IsExpanded &&
                vm.InspectorDiffFiles.Any(row => row.IsShown) &&
                vm.InspectorDiffFiles.Where(row => row.IsShown).All(row => !row.IsExpanded),
                "physical Hide Test Files retains the hidden file's fold and leaves all shown files collapsed");
            ClickPhysical(bulk);
            Require(testRow.IsExpanded && vm.InspectorDiffFiles.Where(row => row.IsShown).All(row => row.IsExpanded),
                "native Changes visible-only bulk disclosure red: the first toolbar click expands only shown files despite the hidden expanded test");
            ClickPhysical(bulk);
            Wait(() => testRow.IsExpanded && vm.InspectorDiffFiles.Where(row => row.IsShown).All(row => !row.IsExpanded),
                "the second native bulk gesture collapses only the shown files");
            ClickPhysical(hideTests);
            Wait(() => hideTests.IsChecked == false && testRow.IsShown && testRow.IsExpanded,
                "restoring the filter reveals the original expanded test file without toggling its fold");
            Header(testRow).BringIntoView();
            Wait(() => Header(testRow).GetVisualDescendants().OfType<Grid>()
                .Any(row => row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible),
                "the original expanded test body renders when its existing row returns to the viewport");
            Require(vm.IsDiffTab && vm.ActiveInspectorFile is null && vm.InspectorDiffFiles.Count == paths.Length,
                "bulk disclosure changes neither file selection, Changes mode nor the represented files");

            void ClickPhysical(Button button)
            {
                Point? point = null;
                Wait(() =>
                {
                    if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                        button.Bounds is not { Width: > 0, Height: > 0 }) return false;
                    foreach (var x in new[] { .5, .25, .75 })
                    foreach (var y in new[] { .5, .25, .75 })
                    {
                        if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } at &&
                            window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                        {
                            point = at;
                            return true;
                        }
                    }
                    return false;
                }, "the actual Changes toolbar or exact file disclosure owns the physical pointer");
                window.MouseMove(point!.Value);
                window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
                Pump(110);
            }

            void OpenFromToolbar()
            {
                var toolbarPoint = Center(jump, window);
                Require(window.InputHitTest(toolbarPoint) is Visual hit &&
                    (ReferenceEquals(hit, jump) || jump.IsVisualAncestorOf(hit)), "the actual Changes jump toolbar receives the physical pointer");
                window.MouseMove(toolbarPoint);
                window.MouseDown(toolbarPoint, MouseButton.Left);
                window.MouseUp(toolbarPoint, MouseButton.Left);
            }

            static void Press(Button row, Key key, PhysicalKey physical)
            {
                var inputHost = TopLevel.GetTopLevel(row) ?? throw new InvalidOperationException("The focused row has no input host.");
                inputHost.KeyPress(key, RawInputModifiers.None, physical, null);
                inputHost.KeyRelease(key, RawInputModifiers.None, physical, null);
            }

            Require(Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "navigating Changes does not modify Git, index, local edits, or fetch");

            StackPanel Header(DiffFileGroupViewModel row) => scroll.GetVisualDescendants().OfType<StackPanel>()
                .Single(itemPanel => itemPanel.Name == "DiffChangeFileRow" && ReferenceEquals(itemPanel.DataContext, row));
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = fixture.FullName, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "inert temporary Git: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> done, string label)
        {
            for (var tick = 0; tick < 160 && !done(); tick++) Pump(25);
            Require(done(), label);
        }
    }
}
