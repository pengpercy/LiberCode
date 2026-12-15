using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffInlineContext()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-inline-context-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            // T3 codeViewContextExpansion.browser.test.ts:29. Re-supply the same partial
            // notes.txt patch in version 2 before asking the unified view for line 30.
            var path = Path.Combine(fixture.FullName, "notes.txt");
            var lines = Enumerable.Range(1, 60).Select(i => $"line {i}").ToArray();
            File.WriteAllText(path, string.Join('\n', lines) + "\n");
            Git("config", "diff.context", "3");
            Git("add", "--", "notes.txt");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            lines[0] = "changed 1";
            lines[^1] = "changed 60";
            var next = string.Join('\n', lines) + "\n";
            File.WriteAllText(path, next);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            Require(patch.Contains("@@ -1,4 +1,4 @@", StringComparison.Ordinal) &&
                patch.Contains("@@ -57,4 +57,4 @@", StringComparison.Ordinal), "real Git emits the two frozen hunk coordinates");

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "temporary local checkout is mounted");
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 800, Height = 600, Content = panel };
            window.Show();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].Lines.Count == 10, "an exact partial patch is loaded");
            var file = vm.InspectorDiffFiles.Single();
            if (!file.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(file);
            var original = file.Lines.ToArray();
            Wait(Partial, "line 57 but not line 30 is visible in the first partial diff");
            var firstOffer = Gap()?.DataContext;
            var selected = Block(4);
            selected.BringIntoView();
            Pump(100);
            var anchor = Caret(0);
            var extent = Caret(4);
            window.MouseMove(anchor);
            window.MouseDown(anchor, MouseButton.Left);
            window.MouseMove(extent, RawInputModifiers.LeftMouseButton);
            window.MouseUp(extent, MouseButton.Left);
            Pump(60);
            Require(SelectionIntact(), "the user dragged a real text selection on line 4");
            Refresh();
            Require(Git("diff", "--no-ext-diff", "HEAD") == patch && file.Lines.SequenceEqual(original),
                "the next complete request returned precisely the same two hunks");
            var button = Gap();
            Require(button is not null, "Changes must expand a hidden interval after the identical patch is refreshed");
            Require(button!.Content is "展开 52 行未更改的代码" or "Expand 52 unchanged lines",
                "the action advertises exactly lines 5 to 56");
            Require(firstOffer is not null && !ReferenceEquals(firstOffer, button.DataContext) && SelectionIntact(),
                "same-patch refresh retires the old offer without remounting the selected line");
            Press(button);
            Wait(() => Rows().Length == 62 && Rows().Any(row => Text(row) == "line 30"),
                "the actual mounted expansion renders line 30 inline");
            var context = Rows().Select(row => (DiffLine)row.DataContext!).Where(line => line.Marker == " ").ToArray();
            Require(context.Select(line => line.Number).SequenceEqual(Enumerable.Range(2, 58).Select(i => i.ToString())) &&
                context.Select(line => line.Source).SequenceEqual(lines[1..^1]) && Gap() is null &&
                file.Lines.SequenceEqual(original) && file.DisplayLines.SequenceEqual(original) &&
                original.Zip(file.Lines).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                SelectionIntact() &&
                file.FullVersions is null && file.AddedLabel == "+2" && file.RemovedLabel == "-2" &&
                vm.DiffTotalAddedLabel == "+2" && vm.DiffTotalRemovedLabel == "-2",
                "only the missing rows are revealed; selection, patch objects, counts and separate version panes are intact");

            Refresh();
            Require(SelectionIntact(), "revoking revealed context preserves the selected original line");
            var latest = next.Replace("line 30\n", "secret newer text\n", StringComparison.Ordinal);
            File.WriteAllText(path, latest);
            Press(Gap()!);
            Wait(() => file.IsFullVersionSourceStale && !file.IsReadingFullVersions &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "DiffFullSourceStaleNotice" &&
                    t.IsEffectivelyVisible), "a changed hidden line requires refresh instead of revealing stale contents");
            Require(Partial() && Rows().All(row => Text(row) != "secret newer text") &&
                Git("rev-parse", "HEAD") == head && index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(path) == latest && !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                "neither expansion nor rejection writes to the index, refs, working file or network");
            // The edit in the middle gives us two intervals. Lose access after reading the
            // first and both full versions: the second click must revoke all earlier additions.
            Refresh(() => Rows().Length == 18 && Gaps().Length == 2);
            var multi = vm.InspectorDiffFiles.Single();
            var raw = multi.Lines.ToArray();
            Press(Gaps()[0]);
            Wait(() => !multi.IsReadingFullVersions && Gaps().Length == 1 && Rows().Any(row => Text(row) == "line 17"),
                "the first of two intervals is revealed independently");
            Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "OpenDiffVersionsButton" &&
                b.IsEffectivelyVisible));
            Wait(() => multi.FullVersions?.NewContents == latest && !multi.IsReadingFullVersions,
                "the same refreshed file also offers current full panes");
            var oversized = new string('x', 1024 * 1024 + 1);
            File.WriteAllText(path, oversized);
            Press(Gap()!);
            Wait(() => !multi.IsReadingFullVersions && multi.FullVersions is null && Gaps().Length == 2 &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Name == "DiffSourceUnavailableNotice" &&
                    t.IsEffectivelyVisible), "unavailable second read withdraws both earlier context and complete panes");
            Require(!multi.IsFullVersionSourceStale && Rows().Length == 18 && Rows().All(row => Text(row) != "line 17") &&
                raw.Zip(multi.Lines).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                Git("rev-parse", "HEAD") == head && index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                File.ReadAllText(path) == oversized, "unreadable is not misreported as a confirmed edit and does not rewrite Git");
            Console.WriteLine("Inline context: same-patch refresh, exact lines 5-56, native drag, stale and unavailable rejection passed.");

            bool SelectionIntact() => ReferenceEquals(Block(4), selected) && selected.IsFocused && selected.SelectedText == "line";
            Point Caret(int index)
            {
                var caret = selected.TextLayout.HitTestTextPosition(index);
                return selected.TranslatePoint(new Point(selected.Padding.Left + caret.Left + 0.5,
                    selected.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached line.");
            }

            Grid[] Rows() => panel.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible)
                .OrderBy(row => row.TranslatePoint(default, panel)!.Value.Y).ToArray();
            static string? Text(Grid row) => row.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text;
            SelectableTextBlock Block(int i) => Rows().Single(row => Text(row) == $"line {i}")
                .GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            Button[] Gaps() => panel.GetVisualDescendants().OfType<Button>().Where(b =>
                b.Name == "ExpandDiffContextButton" && b.IsEffectivelyVisible)
                .OrderBy(b => b.TranslatePoint(default, panel)!.Value.Y).ToArray();
            Button? Gap() => Gaps().SingleOrDefault();
            bool Partial() => Rows().Length == 10 && Rows().Any(row => Text(row) == "line 57") &&
                Rows().All(row => Text(row) != "line 30");
            void Refresh(Func<bool>? ready = null)
            {
                var field = typeof(MainWindowViewModel).GetField("_diffRowsRequest", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var prior = (int)field.GetValue(vm)!;
                Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.RefreshDiffFilesCommand)));
                Wait(() => (int)field.GetValue(vm)! > prior && !vm.IsDiffLoading && (ready?.Invoke() ?? Partial()),
                    "refresh publishes a new complete snapshot with the hidden interval collapsed");
            }

            void Press(Button button)
            {
                button.BringIntoView();
                Pump(100);
                Click(window!, button);
            }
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
            foreach (var key in info.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable Git fixture: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string label)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), label);
        }
    }
}
