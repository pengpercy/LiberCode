using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ThreadDetailsActualUpstream()
    {
        var root = Directory.CreateTempSubdirectory("libercode-thread-tracking-");
        var previousRepo = Environment.GetEnvironmentVariable("GH_REPO");
        Environment.SetEnvironmentVariable("GH_REPO", null);
        Avalonia.Controls.Window? detailsWindow = null;
        try
        {
            var repo = root.CreateSubdirectory("repo").FullName;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            Git("init", "-b", "topic/fixture");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(repo, ".no-hooks"));
            File.WriteAllText(Path.Combine(repo, "notes.txt"), "before\n");
            Git("add", "--", "notes.txt");
            Git("commit", "-m", "seed");
            Git("remote", "add", "team", Path.Combine(root.FullName, "offline-local-remote"));
            Git("update-ref", "refs/remotes/team/review/named", "HEAD");
            Git("branch", "--set-upstream-to=team/review/named", "topic/fixture");
            File.WriteAllText(Path.Combine(repo, "notes.txt"), "after\n");

            var other = root.CreateSubdirectory("other local checkout").FullName;
            GitAt(other, "init", "-qb", "other-repository-only");
            GitAt(other, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "commit", "-qm", "local fixture", "--allow-empty");

            var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var version = typeof(MainWindowViewModel).GetField("_detailsRefreshVersion", hidden)!;
            var refresh = typeof(MainWindowViewModel).GetMethod("LoadThreadDetailsGitAndPrAsync", hidden)!;
            Refresh();
            Require(workspace.IsDetailsGitAvailable && workspace.DetailsBranchName == "topic/fixture" &&
                workspace.DetailsAddedLabel == "+1" && workspace.DetailsRemovedLabel == "-1",
                "real Git refresh shows the local branch and its actual worktree line counts");
            Require(workspace.DetailsCompareRefLabel.Contains("team/review/named", StringComparison.Ordinal) &&
                !workspace.DetailsCompareRefLabel.Contains("origin/", StringComparison.Ordinal),
                "Thread details shows the real qualified tracking branch instead of inventing origin");
            var previousDirectory = Environment.GetEnvironmentVariable("GIT_DIR");
            try
            {
                Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(other, ".git"));
                Refresh();
                Require(workspace.DetailsBranchName == "topic/fixture" &&
                    workspace.DetailsBranches.SequenceEqual(new[] { "topic/fixture" }),
                    "Thread details and the branch picker both stay in the selected local checkout.");
            }
            finally { Environment.SetEnvironmentVariable("GIT_DIR", previousDirectory); }

            var view = new LiberCode.Views.ThreadDetails { DataContext = workspace };
            detailsWindow = new Avalonia.Controls.Window { Width = 420, Height = 640, Content = view };
            detailsWindow.Show();
            Refresh();
            var trackingStatus = Avalonia.Controls.ControlExtensions.FindControl<Avalonia.Controls.TextBlock>(
                view, "ThreadDetailsTrackingStatus");
            Require(trackingStatus is { IsVisible: false },
                $"Thread details has a separate, initially hidden local upstream commit status (found={trackingStatus is not null}, visible={trackingStatus?.IsVisible}, text={trackingStatus?.Text}).");
            Git("switch", "-c", "upstream-tip");
            Git("commit", "--allow-empty", "-m", "remote commit one");
            Git("commit", "--allow-empty", "-m", "remote commit two");
            Git("update-ref", "refs/remotes/team/review/named", "HEAD");
            Git("switch", "topic/fixture");
            Git("commit", "--allow-empty", "-m", "one local commit");
            Refresh();
            Require(trackingStatus is { IsVisible: true } && trackingStatus.Text is
                ("Local tracking info: ↑1 ↓2" or "本地上游记录：↑1 ↓2"),
                "The inspector shows one local-only and two upstream-only commits from real refs.");
            Require(workspace.DetailsAddedLabel == "+1" && workspace.DetailsRemovedLabel == "-1" &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "The status refresh neither fetches nor mixes commit counts with uncommitted line counts.");
            Git("update-ref", "-d", "refs/remotes/team/review/named");
            Refresh();
            Require(trackingStatus is { IsVisible: false } &&
                workspace.DetailsCompareRefLabel.Contains("team/review/named", StringComparison.Ordinal),
                "A missing tracking ref hides unknown counts without forgetting the configured label.");
            Git("branch", "--unset-upstream", "topic/fixture");
            Refresh();
            Require(workspace.IsDetailsGitAvailable &&
                workspace.DetailsCompareRefLabel is "仅工作树" or "Working tree only" &&
                workspace.DetailsAddedLabel == "+1" && workspace.DetailsRemovedLabel == "-1",
                "a branch with no tracking reference still presents the worktree without a false comparison");

            Git("remote", "add", "origin", Path.Combine(root.FullName, "offline-origin"));
            Git("update-ref", "refs/remotes/origin/trunk", "HEAD^");
            Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/trunk");
            var index = File.ReadAllBytes(Path.Combine(repo, ".git", "index"));
            Refresh();
            Require(trackingStatus is { IsVisible: true } && trackingStatus.Text is
                ("No upstream · 1 ahead of origin/trunk" or "未配置上游，比 origin/trunk 多 1 个提交"),
                "The no-upstream feature displays the local commit ahead of the actual default branch.");
            Require(workspace.DetailsCompareRefLabel is "仅工作树" or "Working tree only",
                "a default comparison is never presented as a configured upstream");
            Require(workspace.DetailsAddedLabel == "+1" && workspace.DetailsRemovedLabel == "-1" &&
                index.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(repo, ".git", "index"))) &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")),
                "reading the default branch leaves the real worktree statistics, index and local-only state unchanged.");

            void Refresh()
            {
                // This fixture is a single checkout; it has no worktree thread capture to publish.
                var run = (Task)refresh.Invoke(workspace, [repo, (int)version.GetValue(workspace)!,
                    Array.Empty<KeyValuePair<string, ThreadUiState>>()])!;
                Complete(run);
                Pump(120);
            }

            void Git(params string[] args) => GitAt(repo, args);

            void GitAt(string directory, params string[] args)
            {
                var process = ProjectMachine.Local.RunAsync(directory, "git", args, deadline.Token, environment:
                    new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file", ["GIT_CONFIG_NOSYSTEM"] = "1",
                        ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
                Complete(process);
                Require(process.Result.ExitCode == 0, $"fixture Git succeeds: {process.Result.StdErr}");
            }
        }
        finally
        {
            detailsWindow?.Close();
            Environment.SetEnvironmentVariable("GH_REPO", previousRepo);
            root.Delete(recursive: true);
        }

        static void Complete(Task task)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!task.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(10)) Pump(10);
            Require(task.IsCompleted, "the isolated Git details fixture completed");
            task.GetAwaiter().GetResult();
        }
    }
}
