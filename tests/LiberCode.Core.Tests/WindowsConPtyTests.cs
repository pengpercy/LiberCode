using System.Diagnostics;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WindowsConPtyTests
{
    [Fact]
    public void WindowsArgumentsKeepWhitespaceQuotesAndTrailingSlashInsideOneArgument()
    {
        Assert.Equal("cmd.exe /D \"\" \"folder with space\\\\\" \"with\\\"quote\"",
            WindowsConPtyTransport.BuildCommandLine("cmd.exe", ["/D", "", "folder with space\\", "with\"quote"]));
        Assert.Throws<ArgumentException>(() => WindowsConPtyTransport.BuildCommandLine("cmd", ["unsafe\0argument"]));
    }

    [Fact]
    public void WindowsLaunchPlanPreservesTheExplicitExecutableAndCmdFallback()
    {
        var root = Directory.CreateTempSubdirectory("libercode-conpty-shell-");
        try
        {
            var preferred = Path.Combine(root.FullName, "fixture shell.EXE");
            File.WriteAllText(preferred, "inert fixture, never launched");
            var explicitStart = WindowsConPtyTransport.LocalShell(root.FullName, " " + preferred + " ");
            Assert.Equal(preferred, explicitStart.FileName);
            Assert.Equal(root.FullName, explicitStart.WorkingDirectory);
            Assert.Empty(explicitStart.ArgumentList);

            foreach (var invalid in new[] { "relative.exe", preferred + " --login", Path.Combine(root.FullName, "absent.exe") })
            {
                var fallback = WindowsConPtyTransport.LocalShell(root.FullName, invalid);
                Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), fallback.FileName);
                Assert.Equal("/D", Assert.Single(fallback.ArgumentList));
            }
            var configuredCmd = Path.Combine(root.FullName, "CMD.EXE");
            File.WriteAllText(configuredCmd, "inert fixture, never launched");
            Assert.Equal("/D", Assert.Single(WindowsConPtyTransport.LocalShell(root.FullName, configuredCmd).ArgumentList));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void UnsupportedHostDoesNotStartRedirectedReplacement()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        Assert.False(WindowsConPtyTransport.IsAvailable);
        Assert.Throws<PlatformNotSupportedException>(() => WindowsConPtyTransport.Start(
            new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = Environment.CurrentDirectory }, 80, 24));
    }

    [WindowsConPtyFact]
    public async Task WindowsNativeRouteHandlesShellInputResizeAndExitWhenAvailable()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-conpty-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var session = new InteractivePtySession("conpty", directory.FullName, cols: 80, rows: 24);
            Assert.Equal(InteractiveTerminalKind.WindowsConPty, session.Kind);
            Assert.True(session.SupportsViewportResize);
            session.Resize(95, 35);
            await session.WriteCommandAsync("exit 23", deadline.Token);
            Assert.Equal(23, await session.Completion.WaitAsync(deadline.Token));
        }
        finally { directory.Delete(recursive: true); }
    }
    private sealed class WindowsConPtyFactAttribute : FactAttribute
    {
        public WindowsConPtyFactAttribute()
        {
            if (!WindowsConPtyTransport.IsAvailable) Skip = "Requires Windows 10 version 1809 or later.";
        }
    }
}
