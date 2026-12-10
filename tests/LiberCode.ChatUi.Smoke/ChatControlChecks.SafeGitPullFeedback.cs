using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SafeGitPullFeedback()
    {
        var root = Directory.CreateTempSubdirectory("libercode-pull-feedback-");
        var localOnly = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "file",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };
        var previous = localOnly.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        foreach (var (key, value) in localOnly) Environment.SetEnvironmentVariable(key, value);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var repo = root.CreateSubdirectory("repo").FullName;
            var missing = Path.Combine(root.FullName, "private-missing-fixture-path");
            Git("init", "-b", "main");
            Git("config", "core.hooksPath", Path.Combine(repo, ".no-hooks"));
            Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "commit", "--allow-empty", "-m", "fixture");
            Git("remote", "add", "origin", missing);
            Git("config", "branch.main.remote", "origin");
            Git("config", "branch.main.merge", "refs/heads/main");
            var before = Git("rev-parse", "HEAD");
            var processExit = Complete(ProjectMachine.Local.RunAsync(repo, "git", ["pull"], deadline.Token, environment: localOnly)).ExitCode;
            Require(processExit != 0, "the isolated Git pull returns a real failure exit code");
            var exitText = processExit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var pull = typeof(MainWindowViewModel).GetMethod("RunQuickGitAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
            var (ok, message) = Complete((Task<(bool, string)>)pull.Invoke(null, [repo, new[] { "pull" }])!);
            Require(!ok, "a missing filesystem-only remote causes a real Git pull failure");
            Require((message.Contains("could not access the remote repository", StringComparison.OrdinalIgnoreCase) ||
                     message.Contains("无法访问远端仓库", StringComparison.Ordinal)) &&
                    (message.Contains("Git exit code " + exitText, StringComparison.OrdinalIgnoreCase) ||
                     message.Contains("Git 退出码 " + exitText, StringComparison.Ordinal)) &&
                    !message.Contains("private-missing-fixture-path", StringComparison.Ordinal) &&
                    !message.Contains("fatal:", StringComparison.OrdinalIgnoreCase),
                "Git pull failures explain inaccessible remotes without echoing the configured path");
            Require(Git("rev-parse", "HEAD") == before && !Directory.Exists(missing),
                "the failed fixture action leaves the branch and missing remote untouched");

            string Git(params string[] args)
            {
                var result = Complete(ProjectMachine.Local.RunAsync(repo, "git", args, deadline.Token, environment: localOnly));
                Require(result.ExitCode == 0, $"fixture Git succeeds: {result.StdErr}");
                return result.StdOut.Trim();
            }
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }
        static T Complete<T>(Task<T> task)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!task.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(8)) Pump(10);
            Require(task.IsCompleted, "the isolated Git pull fixture completed");
            return task.GetAwaiter().GetResult();
        }
    }
}
