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
    internal static void NativeOpenExistingDirtyPullRequestWorktree()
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
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("project.location:local-pr-ahead", repo);
            var thread = store.CreateThread("local-pr-ahead", "Fixture", "Review a local PR", Selection);
            var target = store.CreateThread("local-pr-ahead", "Fixture", "Retained local PR worktree", Selection);
            store.WriteThreadUiStates(new Dictionary<string, ThreadUiState>
            {
                [target.ThreadId] = new(false, false, false, null, true, null, branch, linked)
            });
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
                reuse!.BringIntoView(); Pump(70); Click(window, reuse!);
                Wait(() => vm.ActiveThread?.ThreadId == target.ThreadId || vm.PullRequestLocalCheckoutStatus.Length > 0,
                    "the old or new native checkout action finishes on the fixture");
                Wait(() => vm.ActiveThread?.ThreadId == target.ThreadId,
                    "the native command activates the unique existing owned worktree conversation");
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
