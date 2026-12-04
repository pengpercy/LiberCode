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
    public async Task LocalGitReportsMatchingStartAndExitPidEvenWithFailingDiagnosticSink()
    {
        var events = new ConcurrentQueue<GitChildObservation>();
        void Record(GitChildObservation item)
        {
            if (item.Operation == "check-ignore") events.Enqueue(item);
            throw new InvalidOperationException("Diagnostic failures must not affect the Git result.");
        }
        var directory = Directory.CreateTempSubdirectory("libercode-git-log-test-");
        GitChildDiagnostics.Observed += Record;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var result = await ProjectMachine.Local.RunAsync(directory.FullName, "git",
                ["check-ignore", "--invalid-libercode-test-option", "private-fixture-name"], timeout.Token);
            Assert.NotEqual(0, result.ExitCode);
            var observations = events.ToArray();
            Assert.Contains(observations, start => start is { Stage: GitChildStage.Started, Pid: > 0 } &&
                observations.Any(exit => exit.Stage == GitChildStage.Exited && exit.Pid == start.Pid &&
                    exit.ExitCode == result.ExitCode));
        }
        finally
        {
            GitChildDiagnostics.Observed -= Record;
            directory.Delete(recursive: true);
        }
    }
}
