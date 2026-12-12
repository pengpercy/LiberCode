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
    internal static void NativeOpenLocalPullRequestBranch()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string branch = "feature/pr-safe", repository = "demo/view", remote = "https://github.com/demo/view.git";
        const string mine = "My unpublished implementation\n", hold = "Leave this local file intact\n";
        var temp = Directory.CreateTempSubdirectory("libercode-native-pr-checkout-");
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
            Commit("story.txt", "Pull request version\n", "PR head");
            var prHead = Git("rev-parse", "HEAD");
            Git("update-ref", "refs/remotes/origin/" + branch, prHead);
            Commit("mine.txt", mine, "Unpublished feature work");
            var unpublished = Git("rev-parse", "HEAD");
            Git("switch", "main");
            var untracked = Path.Combine(repo, "untracked.txt");
            File.WriteAllText(untracked, hold);
            var refs = Git("show-ref");
            var worktrees = RegisteredWorktrees();
            var calls = new ConcurrentQueue<string[]>();
            var fake = new GitHubSourceControlService(new ProjectMachine(null, (directory, exe, args, _, _, _) =>
            {
                Require(ProjectMachine.Local.SamePath(directory, repo), "the only metadata owner is the disposable Git checkout");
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
                var body = JsonSerializer.Serialize(new[] { new { number = 91, title = "Safe checkout PR", state = "OPEN",
                    url = "https://github.com/demo/view/pull/91", baseRefName = "main", headRefName = branch, headRefOid = prHead,
                    headRepository = new { nameWithOwner = repository }, headRepositoryOwner = new { login = "demo" } } });
                return Task.FromResult((0, body, ""));
            }));
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("project.location:local-pr-ahead", repo);
            var thread = store.CreateThread("local-pr-ahead", "Fixture", "Review a local PR", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var type = typeof(MainWindowViewModel);
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 750, Height = 790, Content = panel };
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
                var checkout = panel.FindControl<Button>("OpenPullRequestLocalBranchButton");
                Require(checkout is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the native selected PR offers actual Open Local Branch, distinct from copying a command");
                Require(calls.Any(call => call.Any(argument => argument.Split(',').Contains("headRefOid") &&
                    argument.Split(',').Contains("headRepository") && argument.Split(',').Contains("headRepositoryOwner"))),
                    "the live PR list requested exact same-repository head evidence");
                checkout!.BringIntoView(); Pump(70); Click(window, checkout!);
                var status = panel.FindControl<TextBlock>("PullRequestLocalCheckoutStatus")!;
                Wait(() => status.IsEffectivelyVisible && status.Text is "已打开本地分支；包含尚未发布的提交。" or
                    "Opened local branch with unpublished commits.", "the inspector reports the branch is ahead of the observed PR head");
                Require(Git("branch", "--show-current") == branch && Git("rev-parse", "HEAD") == unpublished && unpublished != prHead &&
                    File.ReadAllText(Path.Combine(repo, "mine.txt")) == mine && File.ReadAllText(untracked) == hold,
                    "native open preserves the unpublished commit, committed file, and existing untracked work");
                Require(Git("show-ref") == refs && RegisteredWorktrees().SequenceEqual(worktrees) &&
                    Git("remote", "get-url", "origin") == remote && Git("diff", "--cached", "--name-only") == "" &&
                    !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "only the working branch changed; no refs, worktrees, remotes, staging, fetch, or owner changes");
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
            string Git(params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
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
