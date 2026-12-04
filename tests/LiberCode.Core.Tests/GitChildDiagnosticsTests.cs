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
                exit => Assert.Equal(new GitChildObservation("config", GitChildStage.Exited,
                    events.First().Pid, disabled.ExitCode), exit));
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
            Assert.Equal(new GitChildObservation("status", GitChildStage.StartFailed, null, null), Assert.Single(events));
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
                cancel => Assert.Equal(new GitChildObservation("other", GitChildStage.Cancelled,
                    events.First().Pid, null), cancel));
        }
        finally
        {
            GitChildDiagnostics.Observed -= Record;
            directory.Delete(recursive: true);
        }
    }
}
