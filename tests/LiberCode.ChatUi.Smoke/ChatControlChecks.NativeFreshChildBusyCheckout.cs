using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFreshChildBusyCheckout()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "actual fresh checkout guard requires Linux's existing no-follow reader");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep the current unsent conversation draft.";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        using var fixture = new TempInspectorFindDirectory();
        var parent = fixture.Root.CreateSubdirectory("workspace").FullName;
        var peer = fixture.Root.CreateSubdirectory("other-workspace").FullName;
        var fresh = Path.Combine(parent, "new-repo");
        var ignored = Path.Combine(parent, "ignored-repo");
        var requester = Path.Combine(fresh, "src");
        var ignoredRequester = Path.Combine(ignored, "src");
        File.WriteAllText(Path.Combine(parent, "t3.json"), "{\"ignoreRepositories\":[\"ignored-repo\"]}");
        var database = Path.Combine(fixture.Root.FullName, "workspace.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:parent", parent), ("project.location:fresh", requester),
            ("project.location:ignored", ignoredRequester), ("project.location:peer", peer)]);
        var owner = store.CreateThread("parent", "Parent", "workspace local running", Selection);
        var unrelated = store.CreateThread("peer", "Peer", "sibling local running", Selection);
        var target = store.CreateThread("fresh", "Fresh", "Fresh child", Selection);
        var ignoredTarget = store.CreateThread("ignored", "Ignored", "Ignored child", Selection);
        store.WriteComposerDraft(target.ThreadId, draft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = owner };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        // Only the run state is synthetic. Create both Git repositories
        // after the parent workspace was loaded, before any folder refresh.
        SetStatus(owner.ThreadId, ThreadStatus.Running);
        SetStatus(unrelated.ThreadId, ThreadStatus.Running);
        Require(vm.Projects.Single(project => project.Id == owner.ProjectId).Configuration.Folders.Length == 0,
            "busy parent captured no tracked folders before the new child exists");
        var first = InitRepo(fresh);
        var second = InitRepo(ignored);
        Require(vm.Projects.Single(project => project.Id == owner.ProjectId).Configuration.Folders.Length == 0 &&
            !ProjectWorkspace.IsRepository(parent), "the real parent remains an ordinary nonrepo workspace without a synced child record");
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 620, Height = 850, Content = details };
        try
        {
            window.Show(); window.Activate();
            Select(target.ThreadId, requester);
            var pre = vm.SwitchDetailsBranchCommand.ExecutionTask;
            ClickBranch("next");
            Wait(() => vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed, pre), "actual local branch switch request settles");
            var selected = Git(fresh, "symbolic-ref", "--short", "HEAD");
            if (selected == "next" && Git(fresh, "rev-parse", "HEAD") == first.Next && vm.DetailsGitFeedback == "")
                throw new InvalidOperationException("native fresh child busy checkout red: branch switched under the busy unsynced parent workspace");
            Require(selected == "main" && Git(fresh, "rev-parse", "HEAD") == first.Main &&
                vm.DetailsGitFeedback.Contains(owner.Title, StringComparison.Ordinal) &&
                !vm.DetailsGitFeedback.Contains(unrelated.Title, StringComparison.Ordinal) &&
                details.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                    label.Text == vm.DetailsGitFeedback), "actual refusal names only the busy parent, with branch and files untouched");
            CheckUnchanged(fresh, first, switched: false);
            Require(vm.ActiveThread?.ThreadId == target.ThreadId && observer.ReadComposerDraft(target.ThreadId) == draft,
                "refusal keeps the selected conversation and unsent draft");

            // A linked config cannot grant the exception. Even when its
            // external fixture text claims the fresh repo is ignored, the
            // existing no-follow guard must refuse without changing Git.
            var config = Path.Combine(parent, "t3.json");
            var originalConfig = File.ReadAllText(config);
            var outsideConfig = Path.Combine(fixture.Root.FullName, "outside-config.json");
            File.WriteAllText(outsideConfig, "{\"ignoreRepositories\":[\"new-repo\"]}");
            File.Delete(config);
            File.CreateSymbolicLink(config, outsideConfig);
            pre = vm.SwitchDetailsBranchCommand.ExecutionTask;
            ClickBranch("next");
            Wait(() => vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed, pre) && vm.DetailsGitFeedback.Length > 0,
                "linked unverified configuration cannot relax the busy parent refusal");
            CheckUnchanged(fresh, first, switched: false);
            Require(File.ReadAllText(outsideConfig) == "{\"ignoreRepositories\":[\"new-repo\"]}",
                "the outside fixture remains unmodified");
            File.Delete(config);
            // Duplicate decoded authorization keys must not let STJ's
            // last property turn an otherwise owned target into an exception.
            File.WriteAllText(config, "{\"ignoreRepositories\":[],\"ignoreRepositories\":[\"new-repo\"]}");
            pre = vm.SwitchDetailsBranchCommand.ExecutionTask;
            ClickBranch("next");
            Wait(() => vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed, pre) && vm.DetailsGitFeedback.Length > 0,
                "ambiguous duplicate ignore configuration cannot relax the busy parent refusal");
            CheckUnchanged(fresh, first, switched: false);
            File.WriteAllText(config, originalConfig);

            Select(ignoredTarget.ThreadId, ignoredRequester);
            pre = vm.SwitchDetailsBranchCommand.ExecutionTask;
            ClickBranch("next");
            Wait(() => vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed, pre) && vm.DetailsBranchName == "next", "explicit ignored sibling selection may switch");
            CheckUnchanged(ignored, second, switched: true);
            CheckUnchanged(fresh, first, switched: false);
            Require(vm.ActiveThread?.ThreadId == ignoredTarget.ThreadId &&
                vm.Threads.Single(thread => thread.ThreadId == owner.ThreadId).Status == ThreadStatus.Running,
                "the ignored child remains independent while the parent is still busy");

            // Replace the exact configuration name with a different inode.
            // A previous successful ignore must not be retained by path.
            var replacement = Path.Combine(parent, "fixture-replacement.json");
            File.WriteAllText(replacement, "{\"ignoreRepositories\":[]}");
            File.Move(replacement, config, overwrite: true);
            pre = vm.SwitchDetailsBranchCommand.ExecutionTask;
            ClickBranch("main");
            Wait(() => vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed, pre) && vm.DetailsGitFeedback.Contains(owner.Title, StringComparison.Ordinal),
                "new regular configuration identity withdrawing ignore refuses the next explicit switch");
            CheckUnchanged(ignored, second, switched: true);
            File.WriteAllText(config, originalConfig);

            SetStatus(owner.ThreadId, ThreadStatus.Idle);
            Select(target.ThreadId, requester);
            pre = vm.SwitchDetailsBranchCommand.ExecutionTask;
            ClickBranch("next");
            Wait(() => vm.SwitchDetailsBranchCommand.ExecutionTask is { IsCompletedSuccessfully: true } completed &&
                !ReferenceEquals(completed, pre) && vm.DetailsBranchName == "next", "idle parent permits a fresh explicit switch");
            CheckUnchanged(fresh, first, switched: true);
            Require(vm.Threads.Single(thread => thread.ThreadId == unrelated.ThreadId).Status == ThreadStatus.Running &&
                vm.ActiveThread?.ThreadId == target.ThreadId && observer.ReadComposerDraft(target.ThreadId) == draft &&
                observer.GetThread(target.ThreadId)!.Turns.Count == 0 && observer.GetThread(ignoredTarget.ThreadId)!.Turns.Count == 0,
                "independent busy sibling, selected conversation and persisted draft are unchanged by the allowed switch");
            Console.WriteLine("native fresh child busy checkout accepted: actual branch picker refuses unsynced busy parent and ambiguous/replaced/linked config; exact ignored child and idle parent permit local switch");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        void SetStatus(string id, ThreadStatus status)
        {
            var current = vm.Threads.Single(thread => thread.ThreadId == id);
            vm.Threads[vm.Threads.IndexOf(current)] = current with { Status = status };
        }

        void Select(string id, string path)
        {
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == id);
            vm.RefreshThreadDetails();
            Wait(() => vm.ActiveThread?.ThreadId == id && vm.IsDetailsGitAvailable &&
                vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains("next") &&
                (string?)typeof(MainWindowViewModel).GetProperty("InspectorWorkingDirectory", hidden)!.GetValue(vm) == path,
                "actual selected child conversation owns the ready local branch picker");
        }

        void ClickBranch(string branch)
        {
            var picker = details.FindControl<Button>("BranchDropdownButton")!;
            var flyout = (Flyout)picker.Flyout!;
            var content = (StackPanel)flyout.Content!;
            Click(window, picker);
            Button? choice = null;
            Wait(() => flyout.IsOpen && (choice = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0 && button.Content is string label &&
                label == branch)) is not null, "actual local branch choice is visible and switchable");
            var button = choice!;
            var top = TopLevel.GetTopLevel(button)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), top)!.Value;
            Require(top.InputHitTest(point) is Visual hit && (hit == button || button.IsVisualAncestorOf(hit)),
                "physical pointer owns the exact branch row");
            Console.WriteLine("native fresh child busy checkout preflight: real local checkout, fresh child not tracked, exact branch pointer hit");
            top.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left);
        }

        (string Main, string Next, string Refs, string Staged, string Index) InitRepo(string root)
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            Git(root, "init", "-qb", "main");
            Git(root, "config", "user.name", "Fixture");
            Git(root, "config", "user.email", "fixture@example.invalid");
            Git(root, "config", "commit.gpgsign", "false");
            Git(root, "config", "core.hooksPath", Path.Combine(fixture.Root.FullName, "absent-hooks"));
            File.WriteAllText(Path.Combine(root, "version.txt"), "main\n");
            File.WriteAllText(Path.Combine(root, "src", "local.txt"), "base\n");
            Git(root, "add", "--", "."); Git(root, "commit", "-qm", "base");
            var main = Git(root, "rev-parse", "HEAD");
            Git(root, "switch", "-qc", "next");
            File.WriteAllText(Path.Combine(root, "version.txt"), "next\n");
            Git(root, "commit", "-qam", "next");
            var next = Git(root, "rev-parse", "HEAD");
            Git(root, "switch", "-q", "main");
            File.WriteAllText(Path.Combine(root, "src", "local.txt"), "staged\n");
            Git(root, "add", "--", "src/local.txt");
            File.WriteAllText(Path.Combine(root, "src", "local.txt"), "unsaved\n");
            return (main, next, Git(root, "show-ref"), Git(root, "ls-files", "--stage", "--", "src/local.txt"), Git(root, "ls-files", "--stage"));
        }

        void CheckUnchanged(string root, (string Main, string Next, string Refs, string Staged, string Index) expected, bool switched)
        {
            Require(Git(root, "symbolic-ref", "--short", "HEAD") == (switched ? "next" : "main") &&
                Git(root, "rev-parse", "HEAD") == (switched ? expected.Next : expected.Main) &&
                Git(root, "show-ref") == expected.Refs &&
                Git(root, "ls-files", "--stage", "--", "src/local.txt") == expected.Staged &&
                (switched || Git(root, "ls-files", "--stage") == expected.Index) &&
                File.ReadAllText(Path.Combine(root, "src", "local.txt")) == "unsaved\n" &&
                File.ReadAllText(Path.Combine(root, "version.txt")) == (switched ? "next\n" : "main\n") &&
                !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")),
                "actual HEAD, refs, index and dirty file retain the exact permitted state");
        }

        string Git(string root, params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(root, "git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "inert local Git fixture: " + result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> predicate, string message)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate() && clock.Elapsed < TimeSpan.FromSeconds(10)) Pump(20);
            Require(predicate(), message);
        }
    }
}
