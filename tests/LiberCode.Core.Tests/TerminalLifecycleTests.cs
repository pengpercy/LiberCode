using System.Collections.Concurrent;
using System.Diagnostics;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalLifecycleTests
{
    [Fact]
    public async Task ImmediateExitReportsItsCodeAfterBothRedirectedStreams()
    {
        if (OperatingSystem.IsWindows()) return; // This fixture uses POSIX shell syntax.
        var outputs = new ConcurrentQueue<string>();
        using var session = new TerminalSession("immediate", Path.GetTempPath(),
            Command("printf 'last stdout'; printf 'last stderr' >&2; exit 7"), outputs.Enqueue);

        Assert.Equal(7, await session.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(new[] { "last stderr", "last stdout" }, outputs.OrderBy(line => line, StringComparer.Ordinal));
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

    private static ProcessStartInfo Command(string script) => new("/bin/sh")
    {
        WorkingDirectory = Path.GetTempPath(),
        ArgumentList = { "-c", script }
    };
}
