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
