using System.Collections.Concurrent;
using System.Diagnostics;
using LiberCode.Core.Diagnostics;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitChildDiagnosticsTests
{
    [Fact]
    public void AllowedOperationsDoNotIncludeUserParameters()
    {
        var start = new ProcessStartInfo("git");
        foreach (var arg in new[] { "-c", "core.sshCommand=private contents", "worktree", "remove", "--", "/private/repo" })
            start.ArgumentList.Add(arg);
        Assert.Equal("worktree-remove", GitChildDiagnostics.Classify(start));
        start.ArgumentList.Clear();
        start.ArgumentList.Add("secret-looking-alias");
        Assert.Equal("other", GitChildDiagnostics.Classify(start));
        start.FileName = "not-git";
        Assert.Null(GitChildDiagnostics.Classify(start));
    }

    [Theory]
    [InlineData("status", "--namespace", "worktree", "status")]
    [InlineData("worktree-list", "--no-optional-locks", "--git-dir=private/repo", "--namespace=private-space", "-C", "status", "worktree", "list")]
    [InlineData("diff", "--config-env=http.extraHeader=PRIVATE_TOKEN_NAME", "--work-tree", "fetch", "-c", "http.extraHeader=private contents", "diff")]
    [InlineData("rev-parse", "--exec-path=private/tools", "--no-pager", "rev-parse")]
    [InlineData("other", "--exec-path", "status")]
    [InlineData("other", "--help", "worktree", "remove")]
    [InlineData("other", "--unrecognized-global-flag", "push", "status")]
    [InlineData("other", "--namespace", "worktree")]
    [InlineData("other", "--work-tree")]
    [InlineData("other", "-c")]
    public void ClassifiesOnlyFixedCommandLabelsAfterRecognizedGlobalOptions(string expected, params string[] arguments)
    {
        var launch = new ProcessStartInfo("git.exe");
        foreach (var argument in arguments) launch.ArgumentList.Add(argument);
        Assert.Equal(expected, GitChildDiagnostics.Classify(launch));
    }

    [Fact]
    public async Task RealGitRecordsOneElapsedTerminalObservationPerCommand()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-git-duration-");
        var owned = new AsyncLocal<bool>();
        var events = new ConcurrentQueue<GitChildObservation>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        void Record(GitChildObservation item)
        {
            if (owned.Value) events.Enqueue(item);
        }

        try
        {
            await Git("init", "-qb", "fixture");
            await Git("-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", $"core.hooksPath={Path.Combine(directory.FullName, ".no-hooks")}",
                "commit", "-qm", "fixture", "--allow-empty");
            GitChildDiagnostics.Observed += Record;
            owned.Value = true;
            Assert.Equal(await Git("rev-parse", "HEAD"), await Git("rev-parse", "refs/heads/fixture"));
            var seen = events.ToArray();
            Assert.Equal(new[] { GitChildStage.Started, GitChildStage.Exited, GitChildStage.Started, GitChildStage.Exited },
                seen.Select(item => item.Stage));
            Assert.All(seen, item => Assert.Equal("rev-parse", item.Operation));
            Assert.True(seen.Where(item => item.Stage == GitChildStage.Exited)
                .All(item => item.ElapsedMicroseconds is >= 0 && item.ExitCode == 0),
                "Every completed local Git command records its elapsed time exactly once.");
            Assert.All(seen.Where(item => item.Stage == GitChildStage.Started), item => Assert.Null(item.ElapsedMicroseconds));
            var logDirectory = directory.CreateSubdirectory("logs");
            var log = new LocalDiagnosticLog(logDirectory.FullName);
            var firstExit = seen[1];
            log.Write("git.child.rev-parse.exit-0", value: firstExit.Pid, elapsedMicroseconds: firstExit.ElapsedMicroseconds);
            var line = File.ReadAllText(Assert.Single(logDirectory.EnumerateFiles("*.log")).FullName);
            Assert.Contains(FormattableString.Invariant($"value={firstExit.Pid} elapsed_us={firstExit.ElapsedMicroseconds}"), line);
        }
        finally
        {
            GitChildDiagnostics.Observed -= Record;
            directory.Delete(recursive: true);
        }

        async Task<string> Git(params string[] args)
        {
            var result = await ProjectMachine.Local.RunAsync(directory.FullName, "git", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null" });
            Assert.True(result.ExitCode == 0, result.StdErr);
            return result.StdOut;
        }
    }

    [Fact]
    public async Task LocalGitFailureKeepsSameResultWithDiagnosticsAbsentAndThrowing()
    {
        const string privateKey = "libercode-private-fixture-key";
        var owned = new AsyncLocal<bool>();
        var events = new ConcurrentQueue<GitChildObservation>();
        void Throw(GitChildObservation _) => throw new InvalidOperationException("A broken diagnostic sink");
        void Record(GitChildObservation item) { if (owned.Value) events.Enqueue(item); }
        var directory = Directory.CreateTempSubdirectory("libercode-git-log-test-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task<(int ExitCode, string StdOut, string StdErr)> Run() => ProjectMachine.Local.RunAsync(directory.FullName, "git",
                ["-c", "libercode.privatefixture=private-fixture-value", "config", "--" + privateKey], timeout.Token);
            var disabled = await Run();
            Assert.NotEqual(0, disabled.ExitCode);
            Assert.Contains(privateKey, disabled.StdErr);

            GitChildDiagnostics.Observed += Throw;
            GitChildDiagnostics.Observed += Record;
            owned.Value = true;
            Assert.Equal(disabled, await Run());
            Assert.Collection(events,
                start => Assert.True(start is { Operation: "config", Stage: GitChildStage.Started, Pid: > 0, ExitCode: null }),
                exit =>
                {
                    Assert.Equal(new GitChildObservation("config", GitChildStage.Exited,
                        events.First().Pid, disabled.ExitCode), exit with { ElapsedMicroseconds = null });
                    Assert.True(exit.ElapsedMicroseconds is >= 0);
                });
            Assert.All(events, item => Assert.DoesNotContain(privateKey, item.ToString()));
            Assert.All(events, item => Assert.DoesNotContain("private-fixture-value", item.ToString()));
        }
        finally
        {
            GitChildDiagnostics.Observed -= Throw;
            GitChildDiagnostics.Observed -= Record;
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LaunchFailureReportsFixedLabelWithoutPidOrPrivateParameters()
    {
        var owned = new AsyncLocal<bool>();
        var events = new ConcurrentQueue<GitChildObservation>();
        void Record(GitChildObservation item) { if (owned.Value) events.Enqueue(item); }
        var directory = Directory.CreateTempSubdirectory("libercode-git-log-missing-");
        GitChildDiagnostics.Observed += Record;
        try
        {
            owned.Value = true;
            var launch = new ProcessStartInfo(Path.Combine(directory.FullName, OperatingSystem.IsWindows() ? "git.exe" : "git"));
            launch.ArgumentList.Add("status");
            launch.ArgumentList.Add("private-launch-argument");
            await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => ProjectMachine.RunProcessAsync(launch, null, default));
            var failure = Assert.Single(events);
            Assert.Equal(new GitChildObservation("status", GitChildStage.StartFailed, null, null),
                failure with { ElapsedMicroseconds = null });
            Assert.True(failure.ElapsedMicroseconds is >= 0);
        }
        finally
        {
            GitChildDiagnostics.Observed -= Record;
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CancelAfterStartReportsOnlyMatchingPidAndSafeOperation()
    {
        var owned = new AsyncLocal<bool>();
        var events = new ConcurrentQueue<GitChildObservation>();
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        void Record(GitChildObservation item)
        {
            if (!owned.Value) return;
            events.Enqueue(item);
            if (item.Stage == GitChildStage.Started) source.Cancel();
        }
        var directory = Directory.CreateTempSubdirectory("libercode-git-log-cancel-");
        GitChildDiagnostics.Observed += Record;
        try
        {
            owned.Value = true;
            var launch = new ProcessStartInfo("git") { WorkingDirectory = directory.FullName };
            foreach (var arg in new[] { "-c", "http.extraHeader=private-cancel-header", "hash-object", "--stdin" })
                launch.ArgumentList.Add(arg);
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ProjectMachine.RunProcessAsync(launch, "private-cancel-stdin", source.Token));
            Assert.Equal(source.Token, error.CancellationToken);
            Assert.Collection(events,
                start => Assert.True(start is { Operation: "other", Stage: GitChildStage.Started, Pid: > 0, ExitCode: null }),
                cancel =>
                {
                    Assert.Equal(new GitChildObservation("other", GitChildStage.Cancelled,
                        events.First().Pid, null), cancel with { ElapsedMicroseconds = null });
                    Assert.True(cancel.ElapsedMicroseconds is >= 0);
                });
        }
        finally
        {
            GitChildDiagnostics.Observed -= Record;
            directory.Delete(recursive: true);
        }
    }
}
