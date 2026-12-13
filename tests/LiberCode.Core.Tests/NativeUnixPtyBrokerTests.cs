using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeUnixPtyBrokerTests
{
    [LinuxNativeBrokerFact]
    public async Task RealTerminalSupportsAllThreeDescriptorsInitialSizeWinchCtrlCAndActualExit()
    {
        using var fixture = await BuildBrokerAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var pty = MacPtyTransport.StartWithBroker(fixture.Broker, fixture.Shell(), 80, 24);
        var lines = new ConcurrentQueue<string>();
        var reading = ReadLinesAsync(pty.Output, lines, deadline.Token);
        await SendAsync(pty, "stty -echo; test -t 0 && test -t 1 && test -t 2 && stty size && printf 'R%s\\n' EADY\r", deadline.Token);
        await WaitForAsync("READY", lines, deadline.Token);
        Assert.Contains("24 80", lines);

        // A real foreground child handles both signals. No process-group kill
        // or fake renderer resize is used for Ctrl+C and SIGWINCH.
        await SendAsync(pty,
            "/bin/sh -c 'trap \"stty size\" WINCH; trap \"exit 42\" INT; printf S%s\\\\n IGNAL; while :; do sleep 1; done'; code=$?; printf \"I%s %s\\n\" NT \"$code\"\r",
            deadline.Token);
        await WaitForAsync("SIGNAL", lines, deadline.Token);
        pty.Resize(101, 39);
        await WaitForAsync("39 101", lines, deadline.Token);
        await SendAsync(pty, "\u0003", deadline.Token);
        await WaitForAsync("INT 42", lines, deadline.Token);
        await SendAsync(pty, "printf '%s\\n' \"$PWD\"; exit 23\r", deadline.Token);
        Assert.Equal(23, await pty.Completion.WaitAsync(deadline.Token));
        await reading.WaitAsync(deadline.Token);
        Assert.Contains(fixture.WorkingDirectory, lines);
    }

    [LinuxNativeBrokerFact]
    public async Task ClosingHostInputReclaimsTheBrokerAndHangsUpTheForegroundJob()
    {
        using var fixture = await BuildBrokerAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var pty = MacPtyTransport.StartWithBroker(fixture.Broker, fixture.Shell(), 80, 24);
        try
        {
            var lines = new ConcurrentQueue<string>();
            _ = ReadLinesAsync(pty.Output, lines, deadline.Token);
            await SendAsync(pty,
                "stty -echo; /bin/sh -c 'trap \"touch foreground.hup; exit\" HUP; printf C%s\\\\n LOSING; while :; do sleep 1; done'\r",
                deadline.Token);
            await WaitForAsync("CLOSING", lines, deadline.Token);
            await Task.Run(pty.Dispose);
            Assert.Null(await pty.Completion.WaitAsync(deadline.Token));
            var signalMarker = Path.Combine(fixture.WorkingDirectory, "foreground.hup");
            while (!File.Exists(signalMarker)) await Task.Delay(10, deadline.Token);
        }
        finally { pty.Dispose(); }
    }

    [LinuxNativeBrokerFact]
    public async Task ReadinessDoesNotConsumeEarlyOutputAndCancellationDoesNotCorruptLaterFrames()
    {
        using var fixture = await BuildBrokerAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using (var oneShot = MacPtyTransport.StartWithBroker(fixture.Broker,
                   fixture.Shell("-c", "printf 'instant output\\n'; exit 7"), 80, 24))
        {
            using var reader = new StreamReader(oneShot.Output);
            Assert.Equal("instant output", await reader.ReadLineAsync(deadline.Token));
            Assert.Equal(7, await oneShot.Completion.WaitAsync(deadline.Token));
        }

        using var pty = MacPtyTransport.StartWithBroker(fixture.Broker, fixture.Shell(), 80, 24);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SendAsync(pty, "exit 99\r", cancelled.Token));
        await SendAsync(pty, "exit 9\r", deadline.Token);
        Assert.Equal(9, await pty.Completion.WaitAsync(deadline.Token));
        Assert.Throws<TerminalLaunchException>(() =>
            MacPtyTransport.StartWithBroker("/bin/true", fixture.Shell(), 80, 24));
    }

    [LinuxNativeBrokerFact]
    public async Task RejectsAnOversizedProtocolFrameWithoutWaitingForItsBody()
    {
        using var fixture = await BuildBrokerAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var start = new ProcessStartInfo(fixture.Broker)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, WorkingDirectory = fixture.WorkingDirectory
        };
        foreach (var argument in new[] { "80", "24", "/bin/sh", "-i" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        try
        {
            var hello = new byte[4];
            await process.StandardOutput.BaseStream.ReadExactlyAsync(hello, deadline.Token);
            Assert.Equal("LCP1", Encoding.ASCII.GetString(hello));
            // Input length is 4097, exceeding the broker's bounded frame.
            await process.StandardInput.BaseStream.WriteAsync(new byte[] { 1, 0, 0, 0x10, 1 }, deadline.Token);
            await process.StandardInput.BaseStream.FlushAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            Assert.Equal(125, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    [LinuxNativeBrokerFact]
    public async Task FramedLocalModeIsReadFromTheKernelAndChildDataCannotMasqueradeAsAReply()
    {
        using var fixture = await BuildBrokerAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        using var pty = MacPtyTransport.StartWithBroker(fixture.Broker,
            fixture.Shell("-c", """
                stty icanon icrnl opost onlcr -echo || exit 15
                printf 'CANONICAL\n'
                IFS= read -r reply || exit 16
                test "$reply" = y || exit 17
                stty raw -echo || exit 18
                printf '\003\000\000\000\005ABCD\002LCP1LCP2'
                IFS= read -r reply || exit 19
                test "$reply" = done || exit 20
                exit 23
                """), 80, 24, framed: true);
        var marker = new byte["CANONICAL\r\n"u8.Length];
        await pty.Output.ReadExactlyAsync(marker, token);
        Assert.Equal("CANONICAL\r\n"u8.ToArray(), marker);
        Assert.Equal(NativePtyInputMode.Canonical, await pty.ProbeInputModeAsync(token));
        await SendAsync(pty, "y\r", token);
        var data = new byte[18];
        await pty.Output.ReadExactlyAsync(data, token);
        Assert.Equal(new byte[] { 3, 0, 0, 0, 5, 65, 66, 67, 68, 2, 76, 67, 80, 49, 76, 67, 80, 50 }, data);
        Assert.Equal(NativePtyInputMode.Noncanonical, await pty.ProbeInputModeAsync(token));
        await SendAsync(pty, "done\n", token);
        Assert.Equal(23, await pty.Completion.WaitAsync(token));
    }

    [LinuxNativeBrokerFact]
    public void FramedCapabilityProbeUsesTheSameCleanLoaderScopeAsTheNativeLaunch()
    {
        if (!OperatingSystem.IsLinux()) return;
        var temp = Directory.CreateTempSubdirectory("libercode-broker-probe-env-");
        try
        {
            var mount = temp.CreateSubdirectory("appimage-mount");
            var kept = temp.CreateSubdirectory("user-libraries");
            var binary = Path.Combine(temp.FullName, "inert-broker");
            File.WriteAllText(binary, """
                #!/bin/sh
                test "$#" -eq 1 && test "$1" = '--capabilities' || exit 31
                test -z "${APPDIR+x}" && test -z "${APPIMAGE+x}" || exit 32
                test -z "${OWD+x}" && test -z "${ARGV0+x}" || exit 33
                test "$LD_LIBRARY_PATH" = "$FIXTURE_USER_LIBS" || exit 34
                printf 'LCP2\n'
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var probe = MacPtyTransport.CreateCapabilityProbe(binary);
            probe.Environment["APPIMAGE"] = Path.Combine(temp.FullName, "parent.AppImage");
            probe.Environment["APPDIR"] = mount.FullName;
            probe.Environment["ARGV0"] = "parent.AppImage";
            probe.Environment["OWD"] = temp.FullName;
            probe.Environment["LD_LIBRARY_PATH"] = Path.Combine(mount.FullName, "lib") + ":" + kept.FullName;
            probe.Environment["FIXTURE_USER_LIBS"] = kept.FullName;

            Assert.True(MacPtyTransport.ProbeLinuxFramedSupport(probe));
        }
        finally { temp.Delete(recursive: true); }
    }

    private static Task SendAsync(MacPtyTransport pty, string text, CancellationToken token) =>
        pty.WriteAsync(Encoding.UTF8.GetBytes(text), token).AsTask();

    private static async Task ReadLinesAsync(Stream stream, ConcurrentQueue<string> lines, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        try
        {
            while (await reader.ReadLineAsync(token) is { } line) lines.Enqueue(line);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private static async Task WaitForAsync(string exact, ConcurrentQueue<string> lines, CancellationToken token)
    {
        try { while (!lines.Contains(exact)) await Task.Delay(10, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw new TimeoutException($"Expected '{exact}' in PTY output: {string.Join(" | ", lines)}");
        }
    }

    internal static async Task<BrokerFixture> BuildBrokerAsync()
    {
        var root = Directory.CreateTempSubdirectory("libercode-native-broker-");
        try
        {
            var broker = Path.Combine(root.FullName, "pty-broker");
            var cwd = root.CreateSubdirectory("literal $ checkout ' here");
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LiberCode.sln"))) dir = dir.Parent;
            var source = Path.Combine(dir!.FullName, "src", "LiberCode.Core", "Terminal", "Native", "pty-broker.c");
            var compile = new ProcessStartInfo("/usr/bin/cc")
            {
                UseShellExecute = false, RedirectStandardError = true, WorkingDirectory = root.FullName
            };
            foreach (var flag in new[] { "-std=c11", "-Wall", "-Wextra", "-Werror", source, "-lutil", "-o", broker })
                compile.ArgumentList.Add(flag);
            using var process = Process.Start(compile)!;
            using var time = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var errors = await process.StandardError.ReadToEndAsync(time.Token);
            await process.WaitForExitAsync(time.Token);
            Assert.True(process.ExitCode == 0, errors);
            return new(root, cwd.FullName, broker);
        }
        catch
        {
            root.Delete(recursive: true);
            throw;
        }
    }

    internal sealed class BrokerFixture(DirectoryInfo root, string cwd, string broker) : IDisposable
    {
        public string Broker => broker;
        public string WorkingDirectory => cwd;
        public ProcessStartInfo Shell(params string[] arguments)
        {
            var result = new ProcessStartInfo("/bin/sh") { WorkingDirectory = cwd };
            result.Environment.Clear();
            result.Environment["PATH"] = "/usr/bin:/bin";
            result.Environment["TERM"] = "xterm-256color";
            result.Environment["PS1"] = "";
            foreach (var arg in arguments.Length == 0 ? ["-i"] : arguments) result.ArgumentList.Add(arg);
            return result;
        }
        public void Dispose() => root.Delete(recursive: true);
    }

    internal sealed class LinuxNativeBrokerFactAttribute : FactAttribute
    {
        public LinuxNativeBrokerFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/cc") || !File.Exists("/dev/ptmx"))
                Skip = "Requires a native Linux PTY and C compiler.";
        }
    }
}
