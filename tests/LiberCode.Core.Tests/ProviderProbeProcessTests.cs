using System.Diagnostics;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderProbeProcessTests
{
    [Fact]
    public async Task CapturesBothStreamsAndExitCode()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await ProviderProbeProcess.RunAsync(Shell("printf 'stdout'; printf 'stderr' >&2; exit 3"), default);
        Assert.Equal((3, "stdout", "stderr"), result);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" >&2")]
    public async Task StopsFloodingCommandAndDoesNotRetainItsOutput(string redirect)
    {
        if (OperatingSystem.IsWindows()) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<ProviderStartupOutputLimitException>(() => ProviderProbeProcess.RunAsync(
            Shell("while :; do printf 'SYNTHETIC-PRIVATE-OUTPUT'" + redirect + "; done"), deadline.Token, 1024));
        Assert.Contains("output limit", error.Message);
        Assert.DoesNotContain("SYNTHETIC-PRIVATE-OUTPUT", error.Message);
    }

    [Fact]
    public async Task PreCancelledProbeDoesNotStartAChild()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        // A nonexistent command would throw if Start were called.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProviderProbeProcess.RunAsync(
            new ProcessStartInfo("libercode-nonexistent-cancelled-probe"), cancelled.Token));
    }

    private static ProcessStartInfo Shell(string script)
    {
        var info = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(script);
        return info;
    }
}
