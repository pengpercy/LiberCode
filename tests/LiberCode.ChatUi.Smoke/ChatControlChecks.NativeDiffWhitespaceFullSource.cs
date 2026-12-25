using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffWhitespaceFullSource()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-whitespace-full-source-");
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
            // Frozen diffFileContents.test.ts:85, exact original literals.
            Git("config", "diff.context", "1");
            const string before = "a\nb\n  c\nd\ne";
            const string reviewed = "a\nb\nc\nd\nE";
            var path = Path.Combine(fixture.FullName, "file01.ts");
            File.WriteAllText(path, before);
            Git("add", "--", "file01.ts");
            Git("commit", "-qm", "base");
            var head = Git("rev-parse", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            File.WriteAllText(path, reviewed);
            var bytes = File.ReadAllBytes(path);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            Require(patch.Contains("@@ -2,4 +2,4 @@ a", StringComparison.Ordinal) &&
                patch.Contains("-  c\n+c\n d\n-e\n\\ No newline at end of file\n+E\n\\ No newline at end of file", StringComparison.Ordinal),
                "actual local Git produces the frozen hunk's line coordinates and both no-newline records before whitespace projection");

            var engine = new InMemoryOrchestrationEngine();
            var vm = workspace = new MainWindowViewModel(engine);
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null && vm.DraftProject is not null,
                "the temporary local Git checkout is selected");
            var project = vm.DraftProject!;
            var thread = engine.CreateThread(project.Id, project.Name, "Whitespace full source", Selection);
            vm.ActiveThread = thread;
            const string draft = "Preserve unopened source draft.";
            vm.ComposerText = draft;
            var panel = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 820, Height = 760, Content = panel };
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            Wait(() => vm.IsDiffTab && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles[0].Lines.Count == 6,
                "genuine local Changes has the six raw hunk rows");
            var row = vm.InspectorDiffFiles.Single();
            Require(row.RelativePath == "file01.ts" && !vm.IgnoreDiffWhitespace &&
                row.AddedLabel == "+2" && row.RemovedLabel == "-2", "the raw Git file identity and counts match");
            if (!row.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(row);
            var raw = row.Lines.ToArray();
            var expectedRaw = new[] { " 2:b", "-3:  c", "+3:c", " 4:d", "-5:e", "+5:E" };
            Wait(() => Rendered().Select(Key).SequenceEqual(expectedRaw), "actual mounted raw rows include old indentation and both semantic edits");
            var option = panel.GetVisualDescendants().OfType<ToggleButton>().Single(button =>
                button.Name == "IgnoreDiffWhitespaceToggle" && button.IsEffectivelyVisible);
            Press(option);
            var expectedFiltered = new[] { " 2:b", " 3:c", " 4:d", "-5:e", "+5:E" };
            Wait(() => vm.IgnoreDiffWhitespace && Rendered().Select(Key).SequenceEqual(expectedFiltered),
                "actual physical Ignore whitespace projects the frozen new-side context and only the semantic replacement");
            var filtered = Rendered();
            Require(filtered[1].ReviewNumber == "3" && row.AddedLabel == "+1" && row.RemovedLabel == "-1" &&
                vm.DiffTotalAddedLabel == "+1" && vm.DiffTotalRemovedLabel == "-1" &&
                row.Lines.Zip(raw).All(pair => ReferenceEquals(pair.First, pair.Second)) && Unchanged(),
                "one-side context is neutral at line3 and raw reviewed rows remain unchanged");

            var button = panel.GetVisualDescendants().OfType<Button>().Single(candidate =>
                candidate.Name == "OpenDiffVersionsButton" && ReferenceEquals(candidate.DataContext, row) &&
                candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled);
            Press(button);
            Wait(() => !row.IsReadingFullVersions && row.FullVersions is not null &&
                VisibleVersion("DiffOldVersionText") == before && VisibleVersion("DiffNewVersionText") == reviewed,
                "actual mounted full-source panes accept the filtered patch and retain both exact newline-free literals");
            Require(row.FullVersions!.OldContents == before && row.FullVersions.NewContents == reviewed &&
                !row.IsFullVersionSourceStale && !row.IsDiffSourceUnavailable &&
                Rendered().Select(Key).SequenceEqual(expectedFiltered) && row.AddedLabel == "+1" &&
                row.RemovedLabel == "-1" && Unchanged(),
                "full-source load preserves the old two-space indentation and new literal context, no stale or unavailable state");
            Press(button);
            Wait(() => row.FullVersions is null, "physical full versions button closes the actual panes");
            Press(option);
            Wait(() => !vm.IgnoreDiffWhitespace && Rendered().Select(Key).SequenceEqual(expectedRaw),
                "physical toggle restores exact unfiltered review rows");
            Require(row.AddedLabel == "+2" && row.RemovedLabel == "-2" &&
                row.Lines.Zip(raw).All(pair => ReferenceEquals(pair.First, pair.Second)) && Unchanged(),
                "the original Git row identities, index, file bytes, thread and draft stay unchanged");
            Console.WriteLine("native diff whitespace full source accepted: physical Ignore whitespace and exact new-side context, full old/new EOF literals including original indentation, raw restore and Git/session unchanged");

            static string Key(DiffLine line) => line.Marker + line.Number + ":" + line.Source;
            DiffLine[] Rendered() => panel.GetVisualDescendants().OfType<StackPanel>()
                .Single(host => host.Name == "DiffChangeFileRow" && ReferenceEquals(host.DataContext, row))
                .GetVisualDescendants().OfType<Grid>().Where(grid => grid.Name == "DiffChangeLineRow" && grid.IsEffectivelyVisible)
                .Select(grid => (DiffLine)grid.DataContext!).ToArray();
            string? VisibleVersion(string control) => panel.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(text => text.Name == control && ReferenceEquals(text.DataContext, row) && text.IsEffectivelyVisible)?.Text;
            void Press(Control control)
            {
                control.BringIntoView(); Pump(100);
                var point = Center(control, window!);
                Require(window!.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                    "the actual native control owns its physical pointer hit");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
            bool Unchanged() => Git("rev-parse", "HEAD") == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                bytes.SequenceEqual(File.ReadAllBytes(path)) && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                engine.GetThread(thread.ThreadId)?.Turns.Count == 0;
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
