using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useCodeViewFileReveal.test.ts:38. A real work-step click precedes the Changes viewer.
    internal static void NativeDeferredDiffReveal()
    {
        var temp = Directory.CreateTempSubdirectory("native-deferred-diff-");
        var fixture = temp.CreateSubdirectory("project");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            const string target = "right/shared.txt";
            const string other = "left/shared.txt";
            var files = Enumerable.Range(1, 18).Select(i => $"aaa/header-{i:00}.txt")
                .Concat([other, target]).Concat(Enumerable.Range(1, 18).Select(i => $"zzz/footer-{i:00}.txt")).ToArray();
            foreach (var relative in files)
            {
                var path = Path.Combine(fixture.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "base\n");
            }
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            foreach (var relative in files) File.AppendAllText(Path.Combine(fixture.FullName, relative), "local edit\n");
            var head = Git("rev-parse", "HEAD");
            var index = Git("ls-files", "--stage");
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.db"));
            store.WriteSetting("project.location:fixture", fixture.FullName);
            var thread = store.CreateThread("fixture", "Fixture", "First", Selection);
            var peer = store.CreateThread("fixture", "Fixture", "Second", Selection);
            var full = Path.Combine(fixture.FullName, target);
            store.AppendTurn(thread.ThreadId, "Inspect", "Answer", Selection,
                [new TurnActivityItem("edit-one", LiberCode.Contracts.ActivityKind.FileEdit, full, "Updated", Time,
                    ChangedFiles: [full], Lifecycle: TurnActivityLifecycle.Completed)],
                [new InlineFileReference("shared.txt", full, null, "", "TXT")], workLog: MakeWork(0));
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 920, Height = 810, Content = timeline };
            try
            {
                window.Show();
                Pump(270);
                var turn = vm.ActiveTurns.Single();
                var step = turn.VisibleActivities.Single();
                if (!turn.ShowWorkDetails) Click(window, VisibleWorkHeader(timeline), 330);
                var edit = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workStep") && ReferenceEquals(button.DataContext, step));
                if (!step.ShowActivityDetails) Click(window, edit, 330);
                var open = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.OpenDiffInRightPanelCommand));
                Require(step.File?.FullPath == full && ReferenceEquals(open.CommandParameter, step.File) && !vm.IsDiffTab,
                    "the actual expanded edit offers Open diff for its exact scoped reference");
                Click(window, open, 0);
                Require(vm.IsRightPanelOpen && vm.IsDiffTab && vm.InspectorDiffFiles.Count == 0 && window.Content == timeline,
                    "the command opens Changes before Git rows and the viewer exist");

                window.Width = 730;
                window.Height = 380;
                var scroll = Mount();
                var chosen = vm.InspectorDiffFiles.Single(row => row.RelativePath == target);
                var sameName = vm.InspectorDiffFiles.Single(row => row.RelativePath == other);
                Require(scroll.Offset.Y > 200 && Top(chosen) is >= -2 and <= 6 && Top(sameName) < -12,
                    "the deferred work-step reveal must align only right/shared.txt at the top of Changes");
                Require(!chosen.IsExpanded && vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null,
                    "revealing a change does not open a source preview or expand the collapsed row");

                scroll.Offset = new Vector(0, 124);
                Pump(150);
                window.Width += 60;
                Pump(180);
                Near(scroll.Offset.Y, 124, "another layout must not replay the reveal over a manual scroll");
                vm.OpenDiffInRightPanelCommand.Execute(step.File);
                Pump(200);
                Require(Top(chosen) is >= -2 and <= 6, "a new explicit request also works in an already mounted viewer");
                if (OperatingSystem.IsLinux())
                {
                    // Hold only the real second Git phase. A new viewer has neither
                    // applied the reveal nor restored its previous reading offset.
                    window.Content = null;
                    Pump(60);
                    var bin = temp.CreateSubdirectory("bin");
                    var shim = Path.Combine(bin.FullName, "git");
                    var gate = shim + ".gate";
                    var entered = shim + ".entered";
                    var path = Environment.GetEnvironmentVariable("PATH")!;
                    const string gitEnv = "LIBERCODE_FIXTURE_DIFF_REVEAL_GIT";
                    var priorGit = Environment.GetEnvironmentVariable(gitEnv);
                    var git = path.Split(Path.PathSeparator).Where(folder => Path.IsPathFullyQualified(folder))
                        .Select(folder => Path.Combine(folder, "git")).First(File.Exists);
                    File.WriteAllText(shim, """
                        #!/bin/sh
                        if [ "$#" -eq 4 ] && [ "$1" = ls-files ] && [ "$2" = --others ] && [ "$3" = --exclude-standard ] && [ "$4" = -z ]; then
                            echo held >> "$0.entered"
                            while [ -f "$0.gate" ]; do /bin/sleep 0.02; done
                        fi
                        export GIT_ALLOW_PROTOCOL='' GIT_NO_LAZY_FETCH=1 GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
                        exec "$LIBERCODE_FIXTURE_DIFF_REVEAL_GIT" "$@"
                        """ + Environment.NewLine);
                    File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    var untracked = Path.Combine(fixture.FullName, "zzz", "untracked.txt");
                    File.WriteAllText(untracked, "extra file\n");
                    File.WriteAllText(gate, "hold");
                    try
                    {
                        Environment.SetEnvironmentVariable(gitEnv, git);
                        Environment.SetEnvironmentVariable("PATH", bin.FullName + Path.PathSeparator + path);
                        vm.RefreshDiffFilesCommand.Execute(null);
                        vm.OpenDiffInRightPanelCommand.Execute(step.File);
                        var loading = new RightPanelTabs { DataContext = vm };
                        window.Content = loading;
                        scroll = loading.FindControl<ScrollViewer>("InspectorDiffScroll")!;
                        Wait(() => File.Exists(entered) && vm.IsDiffLoading && vm.InspectorDiffFiles.Count == files.Length &&
                            scroll.ScrollBarMaximum.Y > 500, "tracked files are readable before the held untracked scan");
                        Pump(120);
                        chosen = vm.InspectorDiffFiles.Single(row => row.RelativePath == target);
                        Require(Top(chosen) > 250 && scroll.Offset.Y < 5, "no jump occurs in the provisional snapshot");
                        window.MouseWheel(Center(scroll, window), new Vector(0, -2), default);
                        Pump(160);
                        var manual = scroll.Offset.Y;
                        Require(manual > 5 && manual < 200 && vm.IsDiffLoading, "a genuine wheel moved the held viewer");
                        File.Delete(gate);
                        Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Any(row => row.RelativePath == "zzz/untracked.txt"),
                            "the same local Git scan has published the additional file");
                        Pump(200);
                        chosen = vm.InspectorDiffFiles.Single(row => row.RelativePath == target);
                        Require(scroll.Offset.Y > 5 && Math.Abs(scroll.Offset.Y - manual) < 80 && Top(chosen) > 150 &&
                            File.ReadAllLines(entered).Length == 1,
                            "settling a held untracked scan must not override the user's wheel with a pending jump or restore");
                        vm.OpenDiffInRightPanelCommand.Execute(step.File);
                        Pump(220);
                        Require(Top(chosen) is >= -2 and <= 6, "a fresh explicit reveal after the manual override still works");
                    }
                    finally
                    {
                        File.Delete(gate);
                        Environment.SetEnvironmentVariable("PATH", path);
                        Environment.SetEnvironmentVariable(gitEnv, priorGit);
                        File.Delete(untracked);
                    }
                }
                scroll.Offset = default;
                Pump(180);
                window.Content = null;
                Pump(60);
                vm.OpenDiffInRightPanelCommand.Execute(step.File);
                vm.SelectThreadCommand.Execute(peer);
                Pump(320);
                Require(vm.ActiveThread?.ThreadId == peer.ThreadId, "the user has moved to the sibling conversation");
                if (!vm.IsDiffTab || !vm.IsRightPanelOpen) vm.SelectInspectorTabCommand.Execute("Diff");
                scroll = Mount();
                Require(scroll.Offset.Y < 3 && vm.OpenFiles.Count == 0 && vm.ActiveInspectorFile is null,
                    "a pending reveal never follows a new owner even with the same checkout and target file");
                Require(Git("rev-parse", "HEAD") == head && Git("ls-files", "--stage") == index &&
                    Git("diff", "--no-ext-diff", "HEAD") == patch && !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")) &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 1 && store.GetThread(peer.ThreadId)!.Turns.Count == 0,
                    "no Git mutation, fetch or provider submission");

                ScrollViewer Mount()
                {
                    var panel = new RightPanelTabs { DataContext = vm };
                    window.Content = panel;
                    var viewer = panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
                    Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == files.Length && viewer.ScrollBarMaximum.Y > 500,
                        "the real Changes viewer receives the complete bounded local Git snapshot");
                    Pump(230);
                    return viewer;
                }
                double Top(DiffFileGroupViewModel file) => scroll.GetVisualDescendants().OfType<StackPanel>().Single(panel =>
                    panel.Name == "DiffChangeFileRow" && panel.IsEffectivelyVisible && ReferenceEquals(panel.DataContext, file))
                    .TranslatePoint(default, scroll)!.Value.Y;
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }
        NativeDiffAdditionReveal();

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
