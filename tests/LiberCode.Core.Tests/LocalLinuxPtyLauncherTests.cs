using System.Collections.Concurrent;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalLinuxPtyLauncherTests
{
    [Fact]
    public async Task NeverPreparesDefaultSshOrInvalidWorkingDirectory()
    {
        var launcher = new LocalLinuxPtyLauncher();
        var workingDirectory = Path.GetTempPath();
        Assert.Equal(new(LocalLinuxPtyLaunchStatus.NotRequested),
            await launcher.PrepareAsync(workingDirectory, optedIn: false));
        Assert.Equal(new(LocalLinuxPtyLaunchStatus.NonLocal),
            await launcher.PrepareAsync(workingDirectory, optedIn: true, remoteHost: "fixture-only"));
        Assert.Equal(new(LocalLinuxPtyLaunchStatus.InvalidWorkingDirectory),
            await launcher.PrepareAsync("relative", optedIn: true));

        if (!OperatingSystem.IsLinux())
            Assert.Equal(new(LocalLinuxPtyLaunchStatus.Unavailable),
                await launcher.PrepareAsync(workingDirectory, optedIn: true));
        Assert.Equal(TerminalTransport.RedirectedStandardStreams, TerminalSession.Transport);
    }

    [Fact]
    public async Task CancellationDoesNotReturnAReadyPlan()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new LocalLinuxPtyLauncher().PrepareAsync(Path.GetTempPath(), optedIn: true, token: stop.Token));
    }

    [LinuxPtyFact]
    public async Task ActualShellHasPtyOnAllStreamsAndReturnsItsExitCodeWithoutWritingTranscript()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-linux-pty-");
        try
        {
            // Shell metacharacters are allowed in cwd as data, never interpolated
            // into script's fixed command. No project startup script is loaded.
            var directory = fixture.CreateSubdirectory("literal 'checkout' ; dollars $");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var launch = await new LocalLinuxPtyLauncher().PrepareAsync(directory.FullName, optedIn: true, token: timeout.Token);
            Assert.Equal(LocalLinuxPtyLaunchStatus.Ready, launch.Status);
            var plan = Assert.IsType<LocalLinuxPtyLaunchPlan>(launch.Plan);
            Assert.Equal(directory.FullName, plan.WorkingDirectory);
            var spec = plan.CreateStartInfo();
            Assert.Equal("/usr/bin/script", spec.FileName);
            Assert.Equal("exec /bin/sh -i", spec.ArgumentList[^2]);
            Assert.Equal("/dev/null", spec.ArgumentList[^1]);
            Assert.Equal("dumb", spec.Environment["TERM"]);
            Assert.DoesNotContain("ENV", spec.Environment.Keys);
            Assert.DoesNotContain("BASH_ENV", spec.Environment.Keys);
            Assert.DoesNotContain("LD_PRELOAD", spec.Environment.Keys);
            Assert.DoesNotContain("PROMPT_COMMAND", spec.Environment.Keys);

            var output = new ConcurrentQueue<string>();
            using var session = TerminalSession.StartLocalLinuxPty("local-pty-fixture", plan, output.Enqueue);
            Assert.Equal(TerminalTransport.LocalLinuxPseudoterminal, session.ActiveTransport);
            await session.WriteCommandAsync("if test -t 0 && test -t 1 && test -t 2; then printf '%s\\n' PTY_ATTACHED; else exit 5; fi",
                timeout.Token);
            await session.WriteCommandAsync("printf '%s\\n' \"$PWD\"; printf '%s\\n' PTY_STDERR >&2; exit 23", timeout.Token);

            Assert.Equal(23, await session.Completion.WaitAsync(timeout.Token));
            Assert.Contains("PTY_ATTACHED", output);
            Assert.Contains(directory.FullName, output);
            Assert.Contains("PTY_STDERR", output);
            Assert.DoesNotContain(output, line => line.Contains("test -t", StringComparison.Ordinal));
            Assert.Empty(directory.EnumerateFileSystemInfos());
        }
        finally { fixture.Delete(recursive: true); }
    }

    private sealed class LinuxPtyFactAttribute : FactAttribute
    {
        public LinuxPtyFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/script") || !File.Exists("/dev/ptmx"))
                Skip = "Requires util-linux script and a Linux PTY device.";
        }
    }
}
