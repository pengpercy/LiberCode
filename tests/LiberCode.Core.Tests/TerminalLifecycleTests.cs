using System.Collections.Concurrent;
using System.Diagnostics;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalLifecycleTests
{
    [Fact]
    public void LocalTransportCanBeInspectedWithoutLaunchingAShell() =>
        Assert.Equal(TerminalTransport.RedirectedStandardStreams, TerminalSession.Transport);

    [Fact]
    public void MissingExecutableFailsToLaunchWithoutAnyShellOutput()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-terminal-launch-");
        try
        {
            var outputs = new ConcurrentQueue<string>();
            var missing = new ProcessStartInfo(Path.Combine(directory.FullName, "not-a-shell.exe"))
                { WorkingDirectory = directory.FullName };
            var error = Assert.Throws<TerminalLaunchException>(() =>
                new TerminalSession("not-launched", directory.FullName, missing, outputs.Enqueue));
            Assert.NotNull(error.InnerException);
            Assert.Empty(outputs);
            Assert.DoesNotContain(directory.FullName, error.Message);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ImmediateExitReportsItsCodeAfterBothRedirectedStreams()
    {
        var outputs = new ConcurrentQueue<string>();
        var launch = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
                "/D /Q /C \"(echo last stdout)&(echo last stderr 1>&2)&exit /b 7\"") { WorkingDirectory = Path.GetTempPath() }
            : Command("printf 'last stdout'; printf 'last stderr' >&2; exit 7");
        using var session = new TerminalSession("immediate", Path.GetTempPath(), launch, outputs.Enqueue);

        Assert.False(launch.UseShellExecute);
        Assert.True(launch.RedirectStandardInput);
        Assert.True(launch.RedirectStandardOutput);
        Assert.True(launch.RedirectStandardError);
        Assert.Equal(7, await session.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(new[] { "last stderr", "last stdout" },
            outputs.Select(line => line.TrimEnd()).OrderBy(line => line, StringComparer.Ordinal));
        Assert.Equal(7, await session.Completion); // Late observers get the same result.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.WriteCommandAsync("printf should-not-run"));
    }

    [Fact]
    public async Task DisposingASessionWaitingOnInputDoesNotReportANaturalExit()
    {
        if (OperatingSystem.IsWindows()) return;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var session = new TerminalSession("waiting", Path.GetTempPath(),
            Command("printf 'shell ready\\n'; read input"), line =>
            {
                if (line == "shell ready") ready.TrySetResult();
            });

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(session.Completion.IsCompleted);
        session.Dispose();
        Assert.Null(await session.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.WriteCommandAsync("printf should-not-run"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalRacingWithDrainDoesNotTurnTheRealExitIntoAFailure(bool disposeWhileDraining)
    {
        const string lastLine = "fixture-final";
        var pumpEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releasePump = new ManualResetEventSlim();
        var launch = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
                "/D /Q /C \"set /p fixture=&echo fixture-final&exit /b 7\"") { WorkingDirectory = Path.GetTempPath() }
            : Command("IFS= read -r fixture; printf 'fixture-final\\n'; exit 7");

        using var session = new TerminalSession("race", Path.GetTempPath(), launch, line =>
        {
            if (line.TrimEnd() != lastLine) return;
            pumpEntered.TrySetResult();
            // Block just the final output consumer, not the child process.
            releasePump.Wait(TimeSpan.FromSeconds(8));
        });

        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await session.WriteCommandAsync("inert fixture input", deadline.Token);
            await pumpEntered.Task.WaitAsync(deadline.Token);
            Assert.False(session.Completion.IsCompleted);
            if (disposeWhileDraining)
            {
                session.Dispose();
                releasePump.Set();
                Assert.Null(await session.Completion.WaitAsync(deadline.Token));
            }
            else
            {
                releasePump.Set();
                Assert.Equal(7, await session.Completion.WaitAsync(deadline.Token));
                session.Dispose();
                Assert.Equal(7, await session.Completion);
            }
            session.Dispose();
        }
        finally
        {
            releasePump.Set();
        }
    }

    private static ProcessStartInfo Command(string script) => new("/bin/sh")
    {
        WorkingDirectory = Path.GetTempPath(),
        ArgumentList = { "-c", script }
    };
}
