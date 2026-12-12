using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using LiberCode.Core.Git;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ThreadDetailsShipping()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var repo = Directory.CreateTempSubdirectory("libercode-shipping-fixture-");
        var prior = Environment.GetEnvironmentVariable("GH_REPO");
        var priorHost = Environment.GetEnvironmentVariable("GH_HOST");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        Environment.SetEnvironmentVariable("GH_HOST", null);
        Avalonia.Controls.Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo.FullName, ".git", "no-hooks"));
            Git("commit", "--allow-empty", "-qm", "base");
            var parent = Git("rev-parse", "HEAD");
            Git("switch", "-qc", "topic");
            File.WriteAllText(Path.Combine(repo.FullName, "feature.txt"), "feature\n");
            Git("add", "--", "feature.txt");
            Git("commit", "-qm", "feature");
            var topic = Git("rev-parse", "HEAD");
            var squash = Git("commit-tree", "HEAD^{tree}", "-p", parent, "-m", "Squashed feature (#217)");
            Git("config", "remote.origin.url", "https://github.com/fixture/repo.git");
            Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
            Git("update-ref", "refs/remotes/origin/main", squash);
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
            Git("update-ref", "refs/remotes/origin/topic", topic);
            Git("branch", "--set-upstream-to=origin/topic", "topic");
            var source = "fixture";
            var fake = new GitHubSourceControlService(new ProjectMachine(command: async (cwd, exe, args, input, environment, ct) =>
            {
                if (exe == "git") return await ProjectMachine.Local.RunAsync(cwd, exe, args, ct, input: input, environment: environment);
                Require(exe == "gh" && args.Take(2).SequenceEqual(new[] { "pr", "list" }) &&
                    args.Contains("github.com/fixture/repo"), "shipping fixture accepts only its pinned read-only fake provider call");
                return (0, JsonSerializer.Serialize(new[] { new
                {
                    number = 217, title = "Feature", url = "https://github.com/fixture/repo/pull/217", state = "MERGED",
                    headRefName = "topic", baseRefName = "main", headRefOid = topic,
                    headRepository = new { name = "repo" }, headRepositoryOwner = new { login = source }
                } }), "");
            }));
            var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var version = typeof(MainWindowViewModel).GetField("_detailsRefreshVersion", hidden)!;
            var refresh = typeof(MainWindowViewModel).GetMethod("LoadThreadDetailsGitAndPrAsync", hidden)!;
            var view = new LiberCode.Views.ThreadDetails { DataContext = vm };
            window = new Avalonia.Controls.Window { Width = 440, Height = 640, Content = view };
            window.Show();

            Git("update-ref", "-d", "refs/remotes/origin/topic");
            var gone = new GitWorkspaceService().ObserveShippingBranchAsync(repo.FullName, "topic", deadline.Token);
            Complete(gone);
            Require(gone.Result is { HasUpstream: false }, "a pruned configured tracking ref is not a live upstream");
            Refresh();
            Require(Badge() is "No commits to ship · merged" or "已合并 · 无待发布提交",
                "a squash-merged exact tip has nothing to ship after the tracking ref disappears");
            Require(vm.CurrentDetailsBranchPullRequest is { IsMerged: true, Number: 217 }, "the merged PR stays displayed");
            var feature = Path.Combine(repo.FullName, "feature.txt");
            File.AppendAllText(feature, "local edit not in the merge\n");
            Refresh();
            Require(Badge() is "No commits to ship · merged" or "已合并 · 无待发布提交",
                "the merged badge describes commits only while the worktree is dirty");
            Require(vm.DetailsAddedLabel == "+1" && vm.DetailsRemovedLabel == "-0" &&
                Git("status", "--porcelain=v1") == " M feature.txt",
                "the unshipped edit remains visible as a separate worktree change and is not written");
            File.WriteAllText(feature, "feature\n");

            source = "another-owner";
            Refresh();
            Require(!Badge().Contains("merged", StringComparison.OrdinalIgnoreCase) &&
                !Badge().Contains("已合并", StringComparison.Ordinal),
                "a foreign source never gives an affirmative shipping result");

            source = "fixture";
            Git("update-ref", "refs/remotes/origin/topic", topic);
            Git("commit", "--allow-empty", "-qm", "follow-up");
            Refresh();
            var repositoryDefault = Avalonia.Controls.ControlExtensions.FindControl<Avalonia.Controls.TextBlock>(
                view, "ThreadDetailsRepositoryDefaultStatus");
            Require((Badge() is "Local tracking info: ↑1 ↓0" or "本地上游记录：↑1 ↓0") &&
                repositoryDefault is { IsVisible: true, Text: "2 ahead of origin/main" or "比 origin/main 多 2 个提交" },
                "a new commit preserves one upstream-ahead and two default-ahead commits on independent rows");
            Require(vm.CurrentDetailsBranchPullRequest is { IsMerged: true, Number: 217 } &&
                !File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")),
                "passive status keeps the merged PR and never fetches");

            string Badge() => Avalonia.Controls.ControlExtensions.FindControl<Avalonia.Controls.TextBlock>(
                view, "ThreadDetailsTrackingStatus")?.Text ?? "";
            void Refresh()
            {
                var run = (Task)refresh.Invoke(vm, [repo.FullName, (int)version.GetValue(vm)!,
                    Array.Empty<KeyValuePair<string, ThreadUiState>>()])!;
                Complete(run);
                Pump(120);
            }
        }
        finally
        {
            window?.Close();
            Environment.SetEnvironmentVariable("GH_REPO", prior);
            Environment.SetEnvironmentVariable("GH_HOST", priorHost);
            repo.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var run = ProjectMachine.Local.RunAsync(repo.FullName, "git", args, deadline.Token, environment:
                new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            Complete(run);
            Require(run.Result.ExitCode == 0, run.Result.StdErr);
            return run.Result.StdOut.TrimEnd('\r', '\n');
        }

        static void Complete(Task task)
        {
            var timer = Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(12)) Pump(10);
            Require(task.IsCompleted, "shipping fixture completed");
            task.GetAwaiter().GetResult();
        }
    }
}
