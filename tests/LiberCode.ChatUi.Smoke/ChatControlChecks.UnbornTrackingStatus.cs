using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void UnbornTrackingStatus()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-unborn-status-");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var repo = temp.CreateSubdirectory("work").FullName;
            Git("init", "-qb", "draft");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));

            var vm = workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            Require(AddLocalProjectFixture(vm, repo) is null, "the real unborn repository is selected");
            var details = new ThreadDetails { DataContext = vm };
            window = new Window { Width = 460, Height = 630, Content = details };
            window.Show();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "draft" &&
                vm.DetailsCompareRefLabel is "仅工作树" or "Working tree only",
                "the unborn branch is visible without inventing an upstream");
            var counts = details.FindControl<TextBlock>("ThreadDetailsTrackingStatus");
            Require(counts is { IsEffectivelyVisible: false }, "no phantom ahead or behind counts before the first commit");

            Git("remote", "add", "origin", Path.Combine(temp.FullName, "offline-origin"));
            var tree = RunGit("", "mktree");
            var remoteTip = Git("commit-tree", tree, "-m", "remote work without local HEAD");
            Git("update-ref", "refs/remotes/origin/draft", remoteTip);
            Git("config", "branch.draft.remote", "origin");
            Git("config", "branch.draft.merge", "refs/heads/draft");
            vm.RefreshThreadDetails();
            Wait(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "draft" &&
                vm.DetailsCompareRefLabel.Contains("origin/draft", StringComparison.Ordinal),
                "the unborn native branch keeps its actual configured upstream");
            Require(counts is { IsEffectivelyVisible: false } &&
                Git("symbolic-ref", "HEAD") == "refs/heads/draft" &&
                Git("for-each-ref", "--format=%(refname)", "refs/heads/draft") == "" &&
                Git("rev-parse", "refs/remotes/origin/draft") == remoteTip &&
                !File.Exists(Path.Combine(repo, ".git", "index")) &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "upstream visibility creates neither a local commit, phantom counts, staging nor fetch");

            string Git(params string[] args) => RunGit(null, args);
            string RunGit(string? input, params string[] args)
            {
                var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token,
                    input, new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" })).GetAwaiter().GetResult();
                Require(result.ExitCode == 0, result.StdErr);
                return result.StdOut.TrimEnd('\r', '\n');
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
            temp.Delete(recursive: true);
        }

        static void Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate() && timer.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(predicate(), reason);
        }
    }
}
