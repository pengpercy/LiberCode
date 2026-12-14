using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // sharedCheckoutGuard.test.ts:191. The runs are inert projections, not provider sessions.
    internal static void NativeSharedCheckoutOwners()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var uiText = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!;
        var prior = (string)uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        void SetLanguage(string value) => uiText.GetMethod("SetLanguage")!.Invoke(null, [value]);
        var temp = Directory.CreateTempSubdirectory("libercode-busy-owners-");
        var repo = temp.CreateSubdirectory("repo").FullName;
        var nested = Directory.CreateDirectory(Path.Combine(repo, "src")).FullName;
        var child = Directory.CreateDirectory(Path.Combine(repo, "child")).FullName;
        var other = temp.CreateSubdirectory("separate").FullName;
        var previousGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            foreach (var directory in new[] { repo, other, child })
            {
                Git(directory, "init", "-qb", "main");
                Git(directory, "config", "user.email", "fixture@example.invalid");
                Git(directory, "config", "user.name", "Fixture");
                Git(directory, "config", "commit.gpgsign", "false");
                Git(directory, "config", "core.hooksPath", Path.Combine(temp.FullName, "no-hooks"));
                Git(directory, "config", "core.autocrlf", "false");
                File.WriteAllText(Path.Combine(directory, "version.txt"), "original\n");
                Git(directory, "add", "--", "version.txt");
                Git(directory, "commit", "-qm", "seed");
            }
            var version = Path.Combine(repo, "version.txt");
            var local = Path.Combine(nested, "local.txt");
            var original = Git(repo, "rev-parse", "HEAD");
            Git(repo, "switch", "-qc", "next");
            File.WriteAllText(version, "target\n");
            Git(repo, "commit", "-qam", "target");
            var target = Git(repo, "rev-parse", "HEAD");
            Git(repo, "switch", "-q", "main");
            File.WriteAllText(local, "staged\n");
            Git(repo, "add", "--", "src/local.txt");
            File.WriteAllText(local, "unsaved\n");
            var staged = Git(repo, "ls-files", "--stage", "--", "src/local.txt");

            store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, repo) is null && vm.IsProjectDraftOpen && vm.DraftProject?.Location == repo,
                "the request starts at the real root checkout");
            var project = vm.DraftProject!;
            var archived = store.CreateThread(project.Id, project.Name, "archived running", Selection);
            vm.Threads.Add(archived);
            vm.RemoveThreads([archived], archive: true);
            Require(store.ReadThreadUiStates()[archived.ThreadId].IsArchived, "the idle thread was really archived in SQLite");
            // Also register a tracked path to the same checkout for this one owner.
            var sub = new ProjectOption("nested", "Nested", "local", nested, configuration: new ProjectConfiguration
            {
                Folders = [new TrackedProjectFolder(repo, "root")]
            });
            var independent = new ProjectOption("other", "Other", "local", other);
            var inner = new ProjectOption("child", "Child", "local", child);
            vm.Projects.Add(sub);
            vm.Projects.Add(independent);
            vm.Projects.Add(inner);
            var busy = store.CreateThread(sub.Id, sub.Name, "nested running", Selection);
            var unrelated = store.CreateThread(independent.Id, independent.Name, "other running", Selection);
            var separate = store.CreateThread(inner.Id, inner.Name, "child repository running", Selection);
            vm.Threads.Insert(0, busy with { Status = ThreadStatus.Running });
            // Other projects are interleaved before the archived owner, including a real repo under the same path prefix.
            vm.Threads.Insert(1, unrelated with { Status = ThreadStatus.Running });
            vm.Threads.Insert(2, separate with { Status = ThreadStatus.Running });
            Replace(archived with { Status = ThreadStatus.Running });
            SetLanguage("English");

            var details = new ThreadDetails { DataContext = vm };
            var owner = window = new Window { Width = 600, Height = 760, Content = details };
            owner.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains("next"),
                "local branch choices are visible");
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            var index = Path.Combine(repo, ".git", "index");
            var before = File.ReadAllBytes(index);
            var blocked = Attempt(expectBlocked: true);
            Require(blocked.StartsWith("'nested running' and 'archived running' are still working", StringComparison.Ordinal) &&
                !blocked.Contains("more", StringComparison.Ordinal),
                "the visible branch refusal must name exactly the nested and archived owners of this checkout: " + blocked);
            var viewerA = store.CreateThread(project.Id, project.Name, "viewer A", Selection);
            var viewerB = store.CreateThread(project.Id, project.Name, "viewer B", Selection);
            vm.Threads.Add(viewerA);
            vm.Threads.Add(viewerB);
            ChangeOwnerDuringProbe(returnToFirst: false, occupied: true);
            ChangeOwnerDuringProbe(returnToFirst: true, occupied: true);
            Replace(archived with { Status = ThreadStatus.Running, Title = busy.Title });
            Require(Attempt(expectBlocked: true).StartsWith("'nested running' and 'nested running' are still working", StringComparison.Ordinal),
                "equal titles from two different thread IDs remain two owners");
            Replace(archived with { Status = ThreadStatus.Idle });
            SetLanguage("简体中文");
            Require(Attempt(expectBlocked: true) == "线程“nested running”仍在此工作区运行，未切换分支。",
                "the repeated tracked path belongs to the same remaining owner");
            Replace(busy with { Status = ThreadStatus.Idle });
            ChangeOwnerDuringProbe(returnToFirst: true, occupied: false);
            Require(Attempt(expectBlocked: false) == "" && vm.DetailsBranchName == "next" &&
                Git(repo, "symbolic-ref", "HEAD") == "refs/heads/next" && Git(repo, "rev-parse", "HEAD") == target &&
                File.ReadAllText(version) == "target\n", "only the distinct child repo and unrelated project remain busy; the switch succeeds");
            Require(store.ReadThreadUiStates()[archived.ThreadId].IsArchived &&
                vm.Threads.Count(t => t.Status == ThreadStatus.Running &&
                    (t.ThreadId == unrelated.ThreadId || t.ThreadId == separate.ThreadId)) == 2 &&
                Git(other, "branch", "--show-current") == "main" && Git(child, "branch", "--show-current") == "main",
                "switching does not unarchive, cancel or move the other owners");

            void Replace(ThreadRecord changed)
            {
                var row = vm.Threads.Single(t => t.ThreadId == changed.ThreadId);
                vm.Threads[vm.Threads.IndexOf(row)] = changed;
            }

            void ChangeOwnerDuringProbe(bool returnToFirst, bool occupied)
            {
                void Select(ThreadRecord row)
                {
                    vm.SelectThreadCommand.Execute(row);
                    Wait(() => vm.ActiveThread?.ThreadId == row.ThreadId, "the requested viewer has entered");
                    Require(typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)!.GetValue(vm) is string path &&
                        ProjectMachine.Local.SamePath(path, repo), "both viewers use exactly the same project checkout");
                }

                Select(viewerA);
                var service = typeof(MainWindowViewModel).GetField("_gitWorkspace", hidden)!;
                var originalService = service.GetValue(vm);
                var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var sawNested = false;
                var switchAttempts = 0;
                var controlled = new ProjectMachine(command: async (at, executable, args, input, env, token) =>
                {
                    if (executable == "git" && args.FirstOrDefault() == "switch")
                    {
                        Interlocked.Increment(ref switchAttempts);
                        return (1, "", "Unexpected stale switch");
                    }
                    var result = await ProjectMachine.Local.RunAsync(at, executable, args, token, input, env);
                    if (executable == "git" && args is ["rev-parse", "--show-toplevel"] && result.ExitCode == 0)
                    {
                        if (ProjectMachine.Local.SamePath(at, nested)) sawNested = true;
                        if (ProjectMachine.Local.SamePath(at, other) && paused.TrySetResult())
                            await release.Task.WaitAsync(token);
                    }
                    return result;
                });
                service.SetValue(vm, new LiberCode.Core.Git.GitWorkspaceService(controlled));
                try
                {
                    const string latest = "Current visit only";
                    var feedback = Attempt(expectBlocked: false, duringLookup: () =>
                    {
                        Wait(() => paused.Task.IsCompleted, "a real independent repository lookup is held");
                        Require(sawNested == occupied && vm.SwitchDetailsBranchCommand.IsRunning,
                            "the hold is after the nested owner or during the original mandatory scan");
                        Select(viewerB);
                        if (returnToFirst) Select(viewerA);
                        vm.DetailsGitFeedback = latest;
                        release.TrySetResult();
                    });
                    Require(feedback == latest && switchAttempts == 0 && Git(repo, "branch", "--show-current") == "main" &&
                        Git(repo, "rev-parse", "HEAD") == original && File.ReadAllText(version) == "original\n" &&
                        before.AsSpan().SequenceEqual(File.ReadAllBytes(index)),
                        "the departed visit neither publishes stale feedback nor attempts a switch, including a return to A");
                }
                finally
                {
                    release.TrySetResult();
                    service.SetValue(vm, originalService);
                }
            }

            string Attempt(bool expectBlocked, Action? duringLookup = null)
            {
                var last = vm.SwitchDetailsBranchCommand.ExecutionTask;
                Press(picker);
                Button? choice = null;
                Wait(() => flyout.IsOpen && (choice = content.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Content is "next")) is not null,
                    "the picker offers the free target branch");
                Press(choice!);
                duringLookup?.Invoke();
                Wait(() => !flyout.IsOpen && vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } task &&
                    !ReferenceEquals(last, task), "a new branch action completed from the picker");
                if (expectBlocked)
                {
                    Wait(() => vm.DetailsGitFeedback.Length != 0 && details.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsEffectivelyVisible && label.Bounds.Height > 0 && label.Text == vm.DetailsGitFeedback),
                        "the checkout refusal is visible in thread details");
                    Require(!vm.DetailsGitFeedback.Contains(unrelated.Title, StringComparison.Ordinal) &&
                        !vm.DetailsGitFeedback.Contains(separate.Title, StringComparison.Ordinal) &&
                        Git(repo, "symbolic-ref", "HEAD") == "refs/heads/main" && Git(repo, "rev-parse", "HEAD") == original &&
                        File.ReadAllText(version) == "original\n" && before.AsSpan().SequenceEqual(File.ReadAllBytes(index)),
                        "no unrelated name leaks and the rejected switch preserves HEAD, index bytes, and the tracked version");
                }
                Require(Git(repo, "ls-files", "--stage", "--", "src/local.txt") == staged &&
                    File.ReadAllText(local) == "unsaved\n" && Git(repo, "remote") == "",
                    "the staged blob and separate local edit survive each action without any remote");
                return vm.DetailsGitFeedback;
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            store?.Dispose();
            SetLanguage(prior);
            Environment.SetEnvironmentVariable("GH_REPO", previousGhRepo);
            temp.Delete(recursive: true);
        }

        static void Press(Button button)
        {
            Point point = default;
            Wait(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds is { Width: > 0, Height: > 0 } &&
                TopLevel.GetTopLevel(button) is { } host &&
                button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } target &&
                host.InputHitTest(point = target) is Visual hit && (button == hit || button.IsVisualAncestorOf(hit)),
                "the branch button owns its live pointer hit");
            var surface = TopLevel.GetTopLevel(button)!;
            surface.MouseMove(point);
            surface.MouseDown(point, MouseButton.Left);
            surface.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

        string Git(string directory, params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var command = new ProcessStartInfo("git") { WorkingDirectory = directory };
            foreach (var key in command.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                command.Environment.Remove(key);
            command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            command.Environment["GIT_ALLOW_PROTOCOL"] = "";
            command.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            foreach (var arg in args) command.ArgumentList.Add(arg);
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(command, null, limit.Token)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), message);
        }
    }
}
