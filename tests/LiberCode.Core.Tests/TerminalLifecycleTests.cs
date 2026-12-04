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
        Assert.Equal(TerminalInterruptResult.Disposed, await session.TrySendInterruptAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.WriteCommandAsync("printf should-not-run"));
    }

    [Fact]
    public async Task RedirectedStreamsNeverReceiveInterruptBytesOrSimulateExit()
    {
        if (OperatingSystem.IsWindows()) return;
        const string command = """printf 'ready\n'; IFS= read -r fixture; printf 'received:%s\n' "$fixture"; exit 17""";
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new ConcurrentQueue<string>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var session = new TerminalSession("pipe-interrupt", Path.GetTempPath(), Command(command), line =>
        {
            received.Enqueue(line);
            if (line == "ready") ready.TrySetResult();
        });

        await ready.Task.WaitAsync(deadline.Token);
        Assert.Equal(TerminalTransport.RedirectedStandardStreams, session.ActiveTransport);
        Assert.False(session.SupportsInterrupt);
        Assert.False(session.SupportsViewportResize);
        Assert.Equal(TerminalInterruptResult.Unsupported, await session.TrySendInterruptAsync(deadline.Token));
        Assert.False(session.Completion.IsCompleted);
        await session.WriteCommandAsync("ordinary input", deadline.Token);
        Assert.Equal(17, await session.Completion.WaitAsync(deadline.Token));
        Assert.Equal(new[] { "ready", "received:ordinary input" }, received);
        Assert.Equal(TerminalInterruptResult.Exited, await session.TrySendInterruptAsync(deadline.Token));

        session.Dispose();
        Assert.Equal(TerminalInterruptResult.Disposed, await session.TrySendInterruptAsync(deadline.Token));
        Assert.Equal(17, await session.Completion);
    }

    [LinuxPtyFact]
    public async Task VerifiedLocalPtyInterruptsOnlyForegroundInputAndAllowsTheNextCommand()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-pty-interrupt-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var launch = await new LocalLinuxPtyLauncher().PrepareAsync(fixture.FullName, optedIn: true, token: deadline.Token);
            Assert.Equal(LocalLinuxPtyLaunchStatus.Ready, launch.Status);
            var plan = Assert.IsType<LocalLinuxPtyLaunchPlan>(launch.Plan);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var responsive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var session = TerminalSession.StartLocalLinuxPty("verified-pty-interrupt", plan, line =>
            {
                if (line == "ready-tty") ready.TrySetResult();
                if (line == "interrupt-tty") interrupted.TrySetResult();
                if (line == "after-etx") responsive.TrySetResult();
            });
            Assert.Equal(TerminalTransport.LocalLinuxPseudoterminal, session.ActiveTransport);
            Assert.True(session.SupportsInterrupt);
            Assert.False(session.SupportsViewportResize);

            // Only a known disposable foreground shell is waiting for input.
            // A natural newline or session kill cannot make its INT trap run.
            await session.WriteCommandAsync(
                """/bin/sh -c 'marker=tty; trap "echo interrupt-$marker" INT; echo ready-$marker; IFS= read -r fixture'""", deadline.Token);
            await ready.Task.WaitAsync(deadline.Token);
            Assert.Equal(TerminalInterruptResult.Sent, await session.TrySendInterruptAsync(deadline.Token));
            await interrupted.Task.WaitAsync(deadline.Token);
            Assert.False(session.Completion.IsCompleted);
            await session.WriteCommandAsync("printf 'after-%s\n' etx", deadline.Token);
            await responsive.Task.WaitAsync(deadline.Token);
            await session.WriteCommandAsync("exit 17", deadline.Token);
            Assert.Equal(17, await session.Completion.WaitAsync(deadline.Token));
            Assert.Equal(TerminalInterruptResult.Exited, await session.TrySendInterruptAsync(deadline.Token));
            Assert.Empty(fixture.EnumerateFileSystemInfos());
        }
        finally { fixture.Delete(recursive: true); }
    }

    private sealed class LinuxPtyFactAttribute : FactAttribute
    {
        public LinuxPtyFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script"))
                Skip = "Requires util-linux script and a Linux PTY device.";
        }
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
