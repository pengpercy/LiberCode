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
    // Frozen sharedCheckoutGuard.test.ts:337: the requester's root is idle,
    // a tracked-root conversation works elsewhere and a missing tracked
    // folder does not make another running conversation own this checkout.
    internal static void NativeIdleCheckoutWithTrackedWorktree()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var repo = fixture.Root.CreateSubdirectory("repo").FullName;
        var trackedRoot = fixture.Root.CreateSubdirectory("tracked-root").FullName;
        var missingRoot = fixture.Root.CreateSubdirectory("missing-root").FullName;
        var missing = Path.Combine(repo, "missing");
        var isolated = Path.Combine(fixture.Root.FullName, "isolated-worktree");
        const string targetProject = "idle-checkout";
        const string trackedProject = "tracked-isolated-checkout";
        const string missingProject = "tracked-missing-checkout";
        const string targetDraft = "Keep the idle requester's unsent draft.";
        const string trackedDraft = "Keep the isolated owner's unsent draft.";
        const string missingDraft = "Keep the missing-folder owner's unsent draft.";

        Git(repo, "init", "-qb", "main");
        Git(repo, "config", "user.name", "Fixture");
        Git(repo, "config", "user.email", "fixture@example.invalid");
        Git(repo, "config", "commit.gpgsign", "false");
        Git(repo, "config", "core.autocrlf", "false");
        Git(repo, "config", "core.hooksPath", Path.Combine(fixture.Root.FullName, "absent-hooks"));
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        File.WriteAllText(Path.Combine(repo, "src", "local.txt"), "base\n");
        File.WriteAllText(Path.Combine(repo, "version.txt"), "main\n");
        Git(repo, "add", "--", ".");
        Git(repo, "commit", "-qm", "base");
        var main = Git(repo, "rev-parse", "HEAD");
        Git(repo, "switch", "-qc", "next");
        File.WriteAllText(Path.Combine(repo, "version.txt"), "next\n");
        Git(repo, "commit", "-qam", "next");
        var next = Git(repo, "rev-parse", "HEAD");
        Git(repo, "switch", "-q", "main");
        Git(repo, "worktree", "add", "-q", "-b", "isolated", isolated, main);
        Dirty(repo, "requester");
        Dirty(isolated, "isolated");
        var refs = Git(repo, "show-ref");
        var mainIndex = Git(repo, "ls-files", "--stage");
        var mainStaged = Git(repo, "ls-files", "--stage", "--", "src/local.txt");
        var isolatedIndex = Git(isolated, "ls-files", "--stage");

        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:" + targetProject, repo),
            ("project.location:" + trackedProject, trackedRoot),
            ("project.location:" + missingProject, missingRoot),
            (ProjectConfiguration.SettingKey(trackedProject), new ProjectConfiguration
                { Folders = [new TrackedProjectFolder(repo, "Target repository")] }.Serialize()),
            (ProjectConfiguration.SettingKey(missingProject), new ProjectConfiguration
                { Folders = [new TrackedProjectFolder(missing, "Missing target child")] }.Serialize())]);
        var target = store.CreateThread(targetProject, "Target", "local idle", Selection);
        var tracked = store.CreateThread(trackedProject, "Tracked", "tracked worktree running", Selection);
        var absent = store.CreateThread(missingProject, "Missing", "tracked missing running", Selection);
        var trackedState = new ThreadUiState(false, false, false, null, true, null, "isolated", isolated);
        var absentState = new ThreadUiState(false, false, false, null, true, null, null, null);
        store.WriteThreadUiStates([new(tracked.ThreadId, trackedState), new(absent.ThreadId, absentState)]);
        store.WriteComposerDraft(target.ThreadId, targetDraft);
        store.WriteComposerDraft(tracked.ThreadId, trackedDraft);
        store.WriteComposerDraft(absent.ThreadId, missingDraft);

        var vm = new MainWindowViewModel(store) { ActiveThread = target };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        // Only activity statuses are synthetic, as in the frozen guard test.
        // All project roots, tracked records, worktree bindings and Git bytes
        // are live and independently persisted before the native VM loads.
        SetStatus(tracked.ThreadId, ThreadStatus.Running);
        SetStatus(absent.ThreadId, ThreadStatus.Running);
        var directory = typeof(MainWindowViewModel).GetMethod("ComposerDirectory", hidden)!;
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 640, Height = 850, Content = details };
        try
        {
            window.Show();
            window.Activate();
            vm.RefreshThreadDetails();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" &&
                vm.DetailsBranches.Contains("next"), "actual idle root owns a mounted local branch picker");
            Require(vm.ActiveThread?.ThreadId == target.ThreadId &&
                vm.Threads.Single(row => row.ThreadId == target.ThreadId).Status == ThreadStatus.Idle &&
                vm.Threads.Single(row => row.ThreadId == tracked.ThreadId).Status == ThreadStatus.Running &&
                vm.Threads.Single(row => row.ThreadId == absent.ThreadId).Status == ThreadStatus.Running &&
                (string?)directory.Invoke(vm, [vm.Threads.Single(row => row.ThreadId == tracked.ThreadId)]) == isolated &&
                (string?)directory.Invoke(vm, [vm.Threads.Single(row => row.ThreadId == absent.ThreadId)]) == missingRoot &&
                (string?)typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)!.GetValue(vm) == repo &&
                vm.Projects.Single(project => project.Id == trackedProject).Configuration.Folders is [{ Path: var trackedPath }] &&
                trackedPath == repo &&
                vm.Projects.Single(project => project.Id == missingProject).Configuration.Folders is [{ Path: var missingPath }] &&
                missingPath == missing && !Directory.Exists(missing) &&
                !ProjectWorkspace.IsRepository(trackedRoot) && !ProjectWorkspace.IsRepository(missingRoot) &&
                Git(repo, "rev-parse", "--show-toplevel") == repo && Git(isolated, "rev-parse", "--show-toplevel") == isolated &&
                Git(repo, "ls-files", "--stage") == mainIndex,
                "actual root idle, tracked busy owner bound to independent worktree, missing tracked owner busy without checkout");
            AssertDurable();
            Console.WriteLine("native idle tracked checkout preflight: persisted exact tracked worktree and missing folder owners busy while local root is idle.");
            Switch("next");
            Require(vm.DetailsBranchName == "next" && vm.DetailsGitFeedback == "" &&
                vm.ActiveThread?.ThreadId == target.ThreadId &&
                Git(repo, "symbolic-ref", "--short", "HEAD") == "next" && Git(repo, "rev-parse", "HEAD") == next &&
                File.ReadAllText(Path.Combine(repo, "version.txt")) == "next\n" &&
                Git(repo, "ls-files", "--stage", "--", "src/local.txt") == mainStaged &&
                Git(isolated, "symbolic-ref", "--short", "HEAD") == "isolated" &&
                Git(isolated, "rev-parse", "HEAD") == main && Git(isolated, "ls-files", "--stage") == isolatedIndex,
                "actual branch switch reaches exact next commit despite both independent busy tracked owners");
            AssertUnchanged();
            AssertDurable();

            // An independent control must prove the same branch picker really
            // consults local busy ownership, not merely bypasses the guard.
            var blocker = store.CreateThread(targetProject, "Target", "exact local blocker", Selection);
            vm.Threads.Add(blocker with { Status = ThreadStatus.Running });
            var nextIndex = Git(repo, "ls-files", "--stage");
            Switch("main");
            Require(vm.DetailsGitFeedback.Contains(blocker.Title, StringComparison.Ordinal) &&
                !vm.DetailsGitFeedback.Contains(tracked.Title, StringComparison.Ordinal) &&
                !vm.DetailsGitFeedback.Contains(absent.Title, StringComparison.Ordinal) &&
                details.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    text.Text == vm.DetailsGitFeedback) && vm.DetailsBranchName == "next" &&
                Git(repo, "symbolic-ref", "--short", "HEAD") == "next" &&
                Git(repo, "rev-parse", "HEAD") == next && Git(repo, "ls-files", "--stage") == nextIndex,
                "actual picker refuses only the exact same-root blocker and preserves HEAD and index");
            AssertUnchanged();
            AssertDurable();
            Console.WriteLine("native idle tracked checkout accepted: actual idle root switches with isolated tracked and missing busy owners; same-root busy control refuses.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void SetStatus(string threadId, ThreadStatus status)
        {
            var live = vm.Threads.Single(row => row.ThreadId == threadId);
            vm.Threads[vm.Threads.IndexOf(live)] = live with { Status = status };
        }

        void Dirty(string root, string marker)
        {
            var path = Path.Combine(root, "src", "local.txt");
            File.WriteAllText(path, marker + " staged\n");
            Git(root, "add", "--", "src/local.txt");
            File.WriteAllText(path, marker + " unsaved\n");
        }

        void AssertUnchanged()
        {
            Require(Git(repo, "show-ref") == refs &&
                Git(repo, "ls-files", "--stage", "--", "src/local.txt") == mainStaged &&
                File.ReadAllText(Path.Combine(repo, "src", "local.txt")) == "requester unsaved\n" &&
                Git(isolated, "symbolic-ref", "--short", "HEAD") == "isolated" &&
                Git(isolated, "rev-parse", "HEAD") == main && Git(isolated, "ls-files", "--stage") == isolatedIndex &&
                File.ReadAllText(Path.Combine(isolated, "src", "local.txt")) == "isolated unsaved\n" &&
                File.ReadAllText(Path.Combine(isolated, "version.txt")) == "main\n" &&
                !Directory.Exists(missing) && !Directory.EnumerateFileSystemEntries(trackedRoot).Any() &&
                !Directory.EnumerateFileSystemEntries(missingRoot).Any() &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) &&
                vm.Threads.Single(row => row.ThreadId == tracked.ThreadId).Status == ThreadStatus.Running &&
                vm.Threads.Single(row => row.ThreadId == absent.ThreadId).Status == ThreadStatus.Running,
                "independent checkout, dirty and staged bytes, local refs, empty roots and missing path stay unchanged");
        }

        void AssertDurable()
        {
            using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var states = cold.ReadThreadUiStates();
            Require(states[tracked.ThreadId] == trackedState && states[absent.ThreadId] == absentState &&
                cold.ReadComposerDraft(target.ThreadId) == targetDraft &&
                cold.ReadComposerDraft(tracked.ThreadId) == trackedDraft &&
                cold.ReadComposerDraft(absent.ThreadId) == missingDraft &&
                cold.GetThread(target.ThreadId)!.Turns.Count == 0 &&
                cold.GetThread(tracked.ThreadId)!.Turns.Count == 0 &&
                cold.GetThread(absent.ThreadId)!.Turns.Count == 0 &&
                cold.ReadProjectLocations()[trackedProject] == trackedRoot &&
                cold.ReadProjectLocations()[missingProject] == missingRoot &&
                ProjectConfiguration.Read(cold.ReadSetting(ProjectConfiguration.SettingKey(trackedProject))).Folders
                    is [{ Path: var trackedPath }] && trackedPath == repo &&
                ProjectConfiguration.Read(cold.ReadSetting(ProjectConfiguration.SettingKey(missingProject))).Folders
                    is [{ Path: var missingPath }] && missingPath == missing,
                "cold SQLite confirms exact worktree and missing owners, independent drafts and no execution");
        }

        void Switch(string branch)
        {
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            var prior = vm.SwitchDetailsBranchCommand.ExecutionTask;
            var currentBranch = vm.DetailsBranchName;
            Click(window, picker);
            Button? choice = null;
            // Like the existing linked-worktree checkout guard fixture, wait
            // for the picker observation that rebuilds its branch rows. A
            // visible enabled row alone may precede that asynchronous rebuild.
            Wait(() => flyout.IsOpen && vm.DetailsBranchName == currentBranch &&
                vm.DetailsLocalBranchOccupancy.GetValueOrDefault(currentBranch) == DetailsBranchOccupancy.ThisCheckout &&
                vm.DetailsLocalBranchOccupancy.GetValueOrDefault("isolated") == DetailsBranchOccupancy.OtherCheckout &&
                vm.DetailsLocalBranchOccupancy.GetValueOrDefault(branch) == DetailsBranchOccupancy.Local &&
                (choice = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 && button.Content is string label &&
                    label == branch)) is not null, "actual linked-checkout observation completed and available branch is mounted");
            var button = choice!;
            var host = TopLevel.GetTopLevel(button)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
            Require(host.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "actual physical pointer belongs to the exact branch option");
            host.MouseMove(point);
            Require(flyout.IsOpen && button.IsAttachedToVisualTree() && button.IsEffectivelyVisible &&
                button.IsEffectivelyEnabled && host.InputHitTest(point) is Visual movedHit &&
                (ReferenceEquals(movedHit, button) || button.IsVisualAncestorOf(movedHit)),
                "same observed branch row owns the physical pointer after move");
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            try
            {
                Wait(() => !flyout.IsOpen && vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } task &&
                    !ReferenceEquals(task, prior), "new actual branch switch command settled");
            }
            catch (InvalidOperationException)
            {
                Console.WriteLine($"native idle tracked checkout diagnostics: flyout open={flyout.IsOpen}; " +
                    $"same task={ReferenceEquals(vm.SwitchDetailsBranchCommand.ExecutionTask, prior)}; " +
                    $"task status={vm.SwitchDetailsBranchCommand.ExecutionTask?.Status}; branch={vm.DetailsBranchName}; " +
                    $"feedback={vm.DetailsGitFeedback}; row attached={button.IsAttachedToVisualTree()}");
                throw;
            }
        }

        string Git(string root, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(root, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0" }))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "local fixture Git: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(10)) Pump(20);
            Require(predicate(), reason);
        }
    }
}
