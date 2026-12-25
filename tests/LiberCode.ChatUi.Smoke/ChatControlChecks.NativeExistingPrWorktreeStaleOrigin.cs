using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeExistingPrWorktreeStaleOrigin()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string branch = "feature/pr-stale-origin", repository = "demo/view", remote = "https://github.com/demo/view.git";
        const string otherRemote = "https://github.com/demo/other.git";
        const string sourceDraft = "Keep this source draft.", targetDraft = "Keep this worktree draft.";
        const string dirty = "Retained uncommitted work\n", hold = "Leave this local file intact\n";
        var temp = Directory.CreateTempSubdirectory("libercode-native-pr-stale-origin-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            var repo = temp.CreateSubdirectory("checkout").FullName;
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(temp.FullName, "no-hooks"));
            Git("config", "protocol.allow", "never");
            Git("remote", "add", "origin", remote);
            Commit("story.txt", "Main\n", "Main baseline");
            var sourceHead = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/remotes/origin/main", sourceHead);
            Git("switch", "-qc", branch);
            Commit("story.txt", "First pull request head\n", "PR head before rewrite");
            var staleHead = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/remotes/origin/" + branch, staleHead);
            Git("switch", "main");
            var linked = Path.Combine(temp.FullName, "project-owned-existing-worktree");
            Git("worktree", "add", "--", linked, branch);
            Git("switch", "-qc", "fixture-rewrite", staleHead);
            File.WriteAllText(Path.Combine(repo, "story.txt"), "Rewritten pull request head\n");
            Git("add", "--", "story.txt");
            Git("commit", "--amend", "--no-edit", "-q");
            var prHead = Git("rev-parse", "HEAD");
            Git("switch", "main");
            Require(prHead != staleHead, "the live observed pull request head has genuinely changed");
            var untracked = Path.Combine(repo, "untracked.txt");
            File.WriteAllText(untracked, hold);
            var dirtyFile = Path.Combine(linked, "story.txt");
            File.WriteAllText(dirtyFile, dirty);
            var indexPath = GitAt(linked, "rev-parse", "--path-format=absolute", "--git-path", "index");
            var index = File.ReadAllBytes(indexPath);
            var refs = Git("show-ref");
            var worktrees = RegisteredWorktrees();
            var calls = new ConcurrentQueue<string[]>();
            var observedRemotes = new ConcurrentQueue<string>();
            var fake = new GitHubSourceControlService(new ProjectMachine(null, async (directory, exe, args, input, _, token) =>
            {
                Require(ProjectMachine.Local.SamePath(directory, repo) || ProjectMachine.Local.SamePath(directory, linked),
                    "metadata reads are restricted to the two disposable related checkouts");
                Require(input is null, "fixture metadata accepts no stdin");
                if (exe == "git")
                {
                    Require(args.SequenceEqual(["rev-parse", "--show-toplevel"]) ||
                        args.SequenceEqual(["remote", "-v"]) ||
                        args.Count == 3 && args[0] == "config" && args[1] == "--get-regexp",
                        "metadata may only run the actual read-only root, remote and resolution config commands");
                    var result = await ProjectMachine.Local.RunAsync(directory, exe, args, token,
                        environment: ReadOnlyEnvironment());
                    if (ProjectMachine.Local.SamePath(directory, repo) && args.SequenceEqual(["remote", "-v"]) &&
                        result.ExitCode == 0) observedRemotes.Enqueue(result.StdOut);
                    return result;
                }
                // A separately mounted target may refresh its own metadata
                // during activation. Never invoke a real gh executable.
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]),
                    "only fake read-only PR list metadata may be requested");
                if (ProjectMachine.Local.SamePath(directory, linked))
                    return (1, "", "");
                Require(args.Contains("github.com/demo/view"), "the fake snapshot is only for the displayed repository");
                calls.Enqueue(args.ToArray());
                if (args.Contains("--head"))
                {
                    var head = args.ToList().IndexOf("--head");
                    if (head + 1 < args.Count && args[head + 1] != branch) return (0, "[]", "");
                }
                var body = JsonSerializer.Serialize(new[] { new { number = 91, title = "Stale origin PR", state = "OPEN",
                    url = "https://github.com/demo/view/pull/91", baseRefName = "main", headRefName = branch, headRefOid = prHead,
                    headRepository = new { nameWithOwner = repository }, headRepositoryOwner = new { login = "demo" } } });
                return (0, body, "");
            }));
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("project.location:local-pr-ahead", repo);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread("local-pr-ahead", "Fixture", "Review a local PR", Selection);
            var target = store.CreateThread("local-pr-ahead", "Fixture", "Retained local PR worktree", Selection);
            store.WriteComposerDraft(thread.ThreadId, sourceDraft);
            store.WriteComposerDraft(target.ThreadId, targetDraft);
            store.WriteThreadUiStates(new Dictionary<string, ThreadUiState>
            {
                [target.ThreadId] = new(false, false, false, null, true, null, branch, linked)
            });
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var type = typeof(MainWindowViewModel);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var panel = new RightPanelTabs { DataContext = vm };
            var composer = new Composer { DataContext = vm };
            var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,500") };
            Grid.SetColumn(panel, 1);
            layout.Children.Add(composer);
            layout.Children.Add(panel);
            var window = new Window { Width = 1250, Height = 790, Content = layout };
            try
            {
                window.Show(); window.Activate(); Pump(110);
                vm.SelectInspectorTabCommand.Execute("PR");
                Wait(() => vm.InspectorRecentPullRequests.Any(item => item.Number == 91),
                    "the exact live PR arrives through the ordinary app inspector");
                var original = SelectActualRow();
                var reuse = panel.FindControl<Button>("OpenExistingPullRequestWorktreeButton")!;
                Require(reuse is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                    ReferenceEquals(reuse.Command, vm.OpenExistingPullRequestWorktreeCommand) &&
                    vm.SelectedPullRequest == original && Git("rev-parse", "HEAD") == sourceHead,
                    "the actual read-only existing worktree action is visible for this exact selected PR");
                Require(calls.Any(call => call.Any(argument => argument.Split(',').Contains("headRefOid") &&
                    argument.Split(',').Contains("headRepository"))) && observedRemotes.Any(value => value.Contains(remote)),
                    "the real Git origin and fake observed PR head are bound before reuse");
                var sourceIndexPath = Git("rev-parse", "--path-format=absolute", "--git-path", "index");
                var sourceIndex = File.ReadAllBytes(sourceIndexPath);
                var captureCalls = calls.Count;
                var captureRemoteReads = observedRemotes.Count;
                Git("remote", "set-url", "origin", otherRemote);
                Require(Git("remote", "get-url", "origin") == otherRemote &&
                    ReferenceEquals(vm.SelectedPullRequest, original) && reuse.IsEffectivelyVisible && reuse.IsEffectivelyEnabled &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId, "the actual stale selected row remains mounted after only fixture origin changes");
                reuse.BringIntoView(); Pump(70); Click(window, reuse);
                var refusal = panel.FindControl<TextBlock>("PullRequestLocalCheckoutStatus")!;
                Wait(() => refusal.IsEffectivelyVisible && refusal.Text is
                    "无法确认此拉取请求的现有工作树。未变更文件。" or
                    "Could not confirm an existing worktree for this pull request. No files were changed.",
                    "the native stale origin action visibly refuses instead of activating the old bound worktree");
                Require(observedRemotes.Count > captureRemoteReads && observedRemotes.Any(value => value.Contains(otherRemote)) &&
                    calls.Count == captureCalls, "refusal followed actual changed local origin metadata, without another PR list call");
                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == sourceDraft &&
                    store.ReadComposerDraft(thread.ThreadId) == sourceDraft && store.ReadComposerDraft(target.ThreadId) == targetDraft &&
                    store.ReadComposerQueue().Count == 0 && store.ListThreads().Count == 2 &&
                    Git("rev-parse", "HEAD") == sourceHead && File.ReadAllBytes(sourceIndexPath).SequenceEqual(sourceIndex) &&
                    GitAt(linked, "rev-parse", "HEAD") == staleHead && File.ReadAllBytes(indexPath).SequenceEqual(index) &&
                    File.ReadAllText(dirtyFile) == dirty && File.ReadAllText(untracked) == hold &&
                    Git("show-ref") == refs && RegisteredWorktrees().SequenceEqual(worktrees) &&
                    !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                    "refusal leaves source and target owners, both drafts, HEADs, indexes, files, refs and worktrees untouched");
                Console.WriteLine("native stale PR origin refusal accepted: actual changed origin read, existing worktree action refuses, both checkout and draft states unchanged");

                // Restore only the synthetic fixture's origin and request a
                // fresh ordinary PR snapshot through its normal tab lifecycle.
                var refusalRemoteReads = observedRemotes.Count;
                Git("remote", "set-url", "origin", remote);
                vm.SelectInspectorTabCommand.Execute("Files");
                Wait(() => vm.IsFilesTab, "ordinary Files tab retires stale PR view");
                vm.SelectInspectorTabCommand.Execute("PR");
                Wait(() => vm.IsPullRequestTab && vm.InspectorRecentPullRequests.Any(item => item.Number == 91 && !ReferenceEquals(item, original)) &&
                    calls.Count > captureCalls, "ordinary PR refresh publishes a new real row for restored origin");
                var refreshed = SelectActualRow();
                Require(!ReferenceEquals(refreshed, original) && observedRemotes.Skip(refusalRemoteReads).Any(value => value.Contains(remote)) &&
                    Git("remote", "get-url", "origin") == remote,
                    "positive reuse owns a distinctly refreshed row and exact restored local origin");
                reuse = panel.FindControl<Button>("OpenExistingPullRequestWorktreeButton")!;
                Require(reuse.IsEffectivelyVisible && reuse.IsEffectivelyEnabled &&
                    ReferenceEquals(reuse.Command, vm.OpenExistingPullRequestWorktreeCommand),
                    "the same actual read-only entry is now bound to fresh evidence");
                reuse.BringIntoView(); Pump(70); Click(window, reuse);
                Wait(() => vm.ActiveThread?.ThreadId == target.ThreadId,
                    "fresh native command activates the unique existing owned worktree conversation");

                PullRequestItemViewModel SelectActualRow()
                {
                    if (vm.SelectedPullRequest is not null) vm.BackToPullRequestListCommand.Execute(null);
                    Pump(100);
                    var row = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                        button.CommandParameter is PullRequestItemViewModel { Number: 91 });
                    row.BringIntoView(); Pump(60); Click(window, row);
                    Require(vm.SelectedPullRequest?.Number == 91 && Git("rev-parse", "HEAD") == sourceHead,
                        "selecting actual PR details does not switch the checkout on its own");
                    return vm.SelectedPullRequest!;
                }
                var status = composer.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
                Wait(() => status.IsEffectivelyVisible && status.Text is
                    "已打开现有工作树；保留了不同于拉取请求的提交和本地修改。" or
                    "Opened existing worktree; its commit differs from the pull request and local changes were kept.",
                    "the new conversation visibly identifies the dirty worktree as not at the current pull request head");
                var actualDirectory = (string?)type.GetMethod("ComposerDirectory", hidden)!.Invoke(vm, [target]);
                Require(actualDirectory is not null && ProjectMachine.Local.SamePath(actualDirectory, linked) &&
                    GitAt(linked, "rev-parse", "HEAD") == staleHead && GitAt(linked, "branch", "--show-current") == branch &&
                    File.ReadAllText(dirtyFile) == dirty && File.ReadAllBytes(indexPath).SequenceEqual(index),
                    "activation leaves the actual stale linked HEAD, index, and dirty file unchanged");
                Require(Git("show-ref") == refs && RegisteredWorktrees().SequenceEqual(worktrees) &&
                    Git("rev-parse", "HEAD") == sourceHead && File.ReadAllText(untracked) == hold &&
                    !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) &&
                    File.ReadAllBytes(sourceIndexPath).SequenceEqual(sourceIndex) &&
                    vm.ComposerText == targetDraft && store.ReadComposerDraft(thread.ThreadId) == sourceDraft &&
                    store.ReadComposerDraft(target.ThreadId) == targetDraft && store.ReadComposerQueue().Count == 0,
                    "no refs, worktrees, fetch head, source checkout or drafts were changed");
                Console.WriteLine("native stale PR origin regression accepted: restored origin and fresh real PR allow read-only activation, both checkouts and drafts unchanged");
            }
            finally
            {
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            string[] RegisteredWorktrees() => Git("worktree", "list", "--porcelain").Split('\n')
                .Where(line => line.StartsWith("worktree ", StringComparison.Ordinal)).ToArray();
            void Commit(string name, string body, string message)
            {
                File.WriteAllText(Path.Combine(repo, name), body);
                Git("add", "--", name);
                Git("commit", "-qm", message);
            }
            static Dictionary<string, string> ReadOnlyEnvironment() => new()
            {
                ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
                ["GIT_OPTIONAL_LOCKS"] = "0"
            };
            string Git(params string[] args) => GitAt(repo, args);
            string GitAt(string directory, params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git", args, deadline.Token,
                    environment: ReadOnlyEnvironment())).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, result.StdErr);
                return result.StdOut.TrimEnd('\r', '\n');
            }
        }
        finally { temp.Delete(recursive: true); }

        static void Wait(Func<bool> condition, string reason)
        {
            for (var i = 0; i < 300 && !condition(); i++) Pump(20);
            Require(condition(), reason);
        }
    }
}
