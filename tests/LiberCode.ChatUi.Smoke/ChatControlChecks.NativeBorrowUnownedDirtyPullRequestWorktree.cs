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
    internal static void NativeBorrowUnownedDirtyPullRequestWorktree()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string branch = "feature/pr-dirty-worktree", repository = "demo/view", remote = "https://github.com/demo/view.git";
        const string dirty = "Retained uncommitted work\n", hold = "Leave this local file intact\n";
        var temp = Directory.CreateTempSubdirectory("libercode-native-pr-dirty-worktree-");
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
            var fake = new GitHubSourceControlService(new ProjectMachine(null, (directory, exe, args, _, _, _) =>
            {
                Require(ProjectMachine.Local.SamePath(directory, repo) || ProjectMachine.Local.SamePath(directory, linked),
                    "metadata reads are restricted to the two disposable related checkouts");
                if (ProjectMachine.Local.SamePath(directory, linked))
                    return Task.FromResult((1, "", ""));
                if (exe == "git" && args.SequenceEqual(["rev-parse", "--show-toplevel"]))
                    return Task.FromResult((0, repo, ""));
                if (exe == "git" && args.Count > 0 && args[0] == "remote")
                    return Task.FromResult((0, $"origin {remote} (fetch)\norigin {remote} (push)", ""));
                if (exe == "git" && args.Take(2).SequenceEqual(["config", "--get-regexp"]))
                    return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) && args.Contains("github.com/demo/view"),
                    "the fake metadata operation only reads PRs for the exact repository");
                calls.Enqueue(args.ToArray());
                if (args.Contains("--head"))
                {
                    var head = args.ToList().IndexOf("--head");
                    if (head + 1 < args.Count && args[head + 1] != branch) return Task.FromResult((0, "[]", ""));
                }
                var body = JsonSerializer.Serialize(new[] { new { number = 91, title = "Rewritten dirty worktree PR", state = "OPEN",
                    url = "https://github.com/demo/view/pull/91", baseRefName = "main", headRefName = branch, headRefOid = prHead,
                    headRepository = new { nameWithOwner = repository }, headRepositoryOwner = new { login = "demo" } } });
                return Task.FromResult((0, body, ""));
            }));
            var database = Path.Combine(temp.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:local-pr-ahead", repo);
            var thread = store.CreateThread("local-pr-ahead", "Fixture", "Review a local PR", Selection);
            var initialOwners = store.ListThreads().Select(t => t.ThreadId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var type = typeof(MainWindowViewModel);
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
                window.Show(); Pump(110);
                vm.SelectInspectorTabCommand.Execute("PR");
                Wait(() => vm.InspectorRecentPullRequests.Any(item => item.Number == 91),
                    "the exact live PR arrives through the ordinary app inspector");
                if (vm.SelectedPullRequest is not null) vm.BackToPullRequestListCommand.Execute(null);
                Pump(100);
                var row = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                    button.CommandParameter is PullRequestItemViewModel { Number: 91 });
                row.BringIntoView(); Pump(60); Click(window, row);
                Require(vm.SelectedPullRequest?.Number == 91 && Git("rev-parse", "HEAD") == sourceHead,
                    "selecting actual PR details does not switch the checkout on its own");
                // On the old version exercise its closest real native action,
                // which cannot activate this already-checked-out dirty branch.
                var reuse = panel.FindControl<Button>("OpenExistingPullRequestWorktreeButton") ??
                    panel.FindControl<Button>("OpenPullRequestLocalBranchButton");
                Require(reuse is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "actual selected PR details can run a native checkout action");
                Require(calls.Any(call => call.Any(argument => argument.Split(',').Contains("headRefOid") &&
                    argument.Split(',').Contains("headRepository"))), "the exact live PR head is bound before reuse");
                void Offer()
                {
                    reuse!.BringIntoView(); Pump(70); Click(window, reuse!);
                    Wait(() => Confirm() is { IsEffectivelyVisible: true } || vm.PullRequestLocalCheckoutStatus.Length > 0,
                        "the actual native action ends or offers the worktree");
                }

                Button? Confirm() => panel.FindControl<Button>("ConfirmBorrowExistingWorktreeButton");
                void AssertUnchangedOwnership() => Require(vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    store.ListThreads().Select(t => t.ThreadId).OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(initialOwners) &&
                    !store.ReadThreadUiStates().Values.Any(state => state.WorktreePath is { } path && ProjectMachine.Local.SamePath(path, linked)),
                    "offering or canceling creates no conversation or checkout binding");

                Offer();
                Require(Confirm() is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the native PR action offers the exact unowned registered worktree before committing");
                var preview = panel.FindControl<TextBlock>("BorrowExistingWorktreePathLabel")!;
                Require(preview.IsEffectivelyVisible && preview.Text == linked, "the confirmation identifies the exact actual linked path");
                AssertUnchangedOwnership();
                var cancel = panel.FindControl<Button>("CancelBorrowExistingWorktreeButton")!;
                cancel.BringIntoView(); Pump(70); Click(window, cancel);
                Wait(() => Confirm() is not { IsEffectivelyVisible: true }, "the real cancel button dismisses the offer");
                AssertUnchangedOwnership();

                Offer();
                var confirm = Confirm()!;
                confirm.BringIntoView(); Pump(70); Click(window, confirm);
                Wait(() => vm.ActiveThread?.ThreadId is { } id && id != thread.ThreadId,
                    "explicit confirmation activates exactly one conversation on the registered worktree");
                var target = vm.ActiveThread!;
                Require(target.ProjectId == thread.ProjectId && target.Turns.Count == 0 &&
                    store.ListThreads().Count == initialOwners.Length + 1 &&
                    store.ReadThreadUiStates().GetValueOrDefault(target.ThreadId) is { } binding && binding.Branch == branch &&
                    binding.WorktreePath is { } bound && ProjectMachine.Local.SamePath(bound, linked),
                    "only one empty conversation with a durable existing-checkout binding was created");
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
                    !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                    "no refs, worktrees, fetch head, or source checkout were changed");
                using var reopened = new SqliteOrchestrationEngine(database);
                var reopenedVm = new MainWindowViewModel(reopened);
                try
                {
                    var restored = reopenedVm.Threads.Single(item => item.ThreadId == target.ThreadId);
                    reopenedVm.ActiveThread = restored;
                    var restoredPath = (string?)type.GetMethod("ComposerDirectory", hidden)!.Invoke(reopenedVm, [restored]);
                    Require(restoredPath is not null && ProjectMachine.Local.SamePath(restoredPath, linked) &&
                        reopened.ListThreads().Count == initialOwners.Length + 1 && reopened.ReadManagedWorktree(linked) is null &&
                        restored.Turns.Count == 0, "SQLite reopening retains the same borrowed path, not a managed checkout or executed task");
                }
                finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(reopenedVm, null); }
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
            string Git(params string[] args) => GitAt(repo, args);
            string GitAt(string directory, params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(directory, "git", args, deadline.Token,
                    environment: new Dictionary<string, string> { ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_ALLOW_PROTOCOL"] = "",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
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
