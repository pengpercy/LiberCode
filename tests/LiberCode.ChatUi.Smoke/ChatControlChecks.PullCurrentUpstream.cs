using System.Diagnostics;
using System.Reflection;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void PullCurrentUpstream(bool missingTracking = false, bool refuseUnconfigured = false)
    {
        var root = Directory.CreateTempSubdirectory("libercode-pull-scope-");
        var localOnly = new Dictionary<string, string>
        {
            ["GIT_ALLOW_PROTOCOL"] = "file",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
            ["GIT_CONFIG_NOSYSTEM"] = "1"
        };
        var previous = localOnly.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        foreach (var (key, value) in localOnly) Environment.SetEnvironmentVariable(key, value);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            foreach (var custom in new[] { false, true })
            {
                var fixture = root.CreateSubdirectory(custom ? "custom" : "ordinary").FullName;
                var remote = Path.Combine(fixture, "remote");
                var maker = Path.Combine(fixture, "maker");
                var clone = Path.Combine(fixture, "checkout");
                Git(fixture, "init", "--bare", "-b", "main", remote);
                Git(fixture, "init", "-b", "main", maker);
                Commit(maker, "baseline");
                Git(maker, "remote", "add", "origin", remote);
                Git(maker, "push", "origin", "main");
                Git(fixture, "clone", remote, clone);
                var previousTip = Git(clone, "rev-parse", "HEAD");
                Commit(maker, "new branch work");
                var expected = Git(maker, "rev-parse", "HEAD");
                Git(maker, "push", "origin", "main", "HEAD:refs/heads/other");
                var prefix = "refs/remotes/origin";
                if (refuseUnconfigured)
                {
                    if (custom) Git(clone, "switch", "--detach");
                    else Git(clone, "switch", "--no-track", "-c", "local-without-upstream");
                    var fetchHead = Path.Combine(clone, ".git", "FETCH_HEAD");
                    var previousFetch = File.Exists(fetchHead) ? File.ReadAllText(fetchHead) : null;
                    var perform = typeof(MainWindowViewModel).GetMethod("RunQuickGitAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                    var (accepted, notice) = Complete((Task<(bool, string)>)perform.Invoke(null, [clone, new[] { "pull" }])!);
                    var afterFetch = File.Exists(fetchHead) ? File.ReadAllText(fetchHead) : null;
                    Require(!accepted && Git(clone, "rev-parse", "HEAD") == previousTip &&
                        Git(clone, "rev-parse", prefix + "/main") == previousTip && previousFetch == afterFetch &&
                        Git(clone, "for-each-ref", "--format=%(refname)", prefix + "/other").Length == 0,
                        "Pull stops before fetching when no unique upstream can be confirmed.");
                    Require(custom
                        ? notice.Contains("detached HEAD", StringComparison.OrdinalIgnoreCase) || notice.Contains("分离的 HEAD", StringComparison.Ordinal)
                        : notice.Contains("configure a single upstream", StringComparison.OrdinalIgnoreCase) || notice.Contains("配置唯一的上游", StringComparison.Ordinal),
                        "untracked branches and detached HEAD receive different recovery guidance");
                    continue;
                }
                if (custom)
                {
                    Git(clone, "remote", "rename", "origin", "team/upstream");
                    prefix = "refs/remotes/team/upstream/mapped";
                    Git(clone, "config", "remote.team/upstream.fetch", $"+refs/heads/*:{prefix}/*");
                    Git(clone, "update-ref", prefix + "/main", previousTip);
                }

                if (missingTracking)
                {
                    Git(clone, "update-ref", "-d", prefix + "/main");
                    Require(Git(clone, "for-each-ref", "--format=%(refname)", prefix + "/main").Length == 0,
                        "the configured tracking reference is deliberately absent before pull");
                }

                var lockPath = Path.Combine(clone, ".git", prefix.Replace('/', Path.DirectorySeparatorChar), "other.lock");
                Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
                File.WriteAllText(lockPath, "foreign fixture lock");
                var pull = typeof(MainWindowViewModel).GetMethod("RunQuickGitAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                var (ok, feedback) = Complete((Task<(bool, string)>)pull.Invoke(null, [clone, new[] { "pull" }])!);
                Require(ok && Git(clone, "rev-parse", "HEAD") == expected &&
                    Git(clone, "rev-parse", prefix + "/main") == expected &&
                    File.ReadAllText(lockPath) == "foreign fixture lock",
                    "Pull advances the configured branch without touching an unrelated tracking lock");
                if (missingTracking)
                {
                    var alias = custom ? "team/upstream" : "origin";
                    Require(Git(clone, "symbolic-ref", "HEAD") == "refs/heads/main" &&
                        Git(clone, "config", "branch.main.remote") == alias &&
                        Git(clone, "config", "branch.main.merge") == "refs/heads/main",
                        "pull restores the tracking ref without changing the selected branch or its configured upstream");
                    Require(feedback.Contains(alias + "/main", StringComparison.Ordinal) &&
                        !feedback.Contains(fixture, StringComparison.Ordinal),
                        "A successful pull identifies the configured upstream even when its tracking ref did not exist.");
                }
            }

            void Commit(string at, string message) => Git(at, "-c", "user.name=Fixture",
                "-c", "user.email=fixture@example.invalid", "-c", "commit.gpgsign=false",
                "-c", $"core.hooksPath={Path.Combine(at, ".no-hooks")}", "commit", "--allow-empty", "-m", message);

            string Git(string at, params string[] args)
            {
                var result = Complete(ProjectMachine.Local.RunAsync(at, "git", args, deadline.Token, environment: localOnly));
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
            Require(task.IsCompleted, "the isolated scoped Git pull fixture completed");
            return task.GetAwaiter().GetResult();
        }
    }
}
