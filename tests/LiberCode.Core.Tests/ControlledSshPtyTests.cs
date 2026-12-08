using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ControlledSshPtyTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-controlled-ssh-pty-");

    [Fact]
    public async Task ProductionSessionRequiresExactProofAndForwardsGeometryAndInterruptBytes()
    {
        var plan = Prepare(true, "fixture@known-host", "/work/safe 'checkout;$HOME")!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        CapturedTransport? launched = null;
        using var session = await InteractivePtySession.StartControlledSshAsync("fixture", plan, new VtScreenBuffer(), start =>
        {
            var args = start.ArgumentList;
            Assert.Contains("-tt", args);
            Assert.Contains("BatchMode=yes", args);
            Assert.Contains("StrictHostKeyChecking=yes", args);
            Assert.Contains("ForwardAgent=no", args);
            Assert.Contains("ClearAllForwardings=yes", args);
            Assert.Contains("ControlPath=none", args);
            Assert.Equal(["--", "fixture@known-host"], args.Skip(args.Count - 3).Take(2));
            Assert.Contains("test -t 0", args[^1]);
            Assert.Contains("test -t 1", args[^1]);
            Assert.Contains("test -t 2", args[^1]);
            Assert.Contains("'\\''", args[^1]);
            Assert.Contains("safe ", args[^1]);
            var marker = ExtractChallenge(args[^1]);
            // Markers may be fragmented across reads, and a startup banner
            // before proof must not look like a running verified shell.
            return launched = new CapturedTransport(Encoding.ASCII.GetBytes("unverified banner\r\n" + marker + "remote prompt>"), 3);
        }, stop.Token);
        Assert.Equal(InteractiveTerminalKind.SshPty, session.Kind);
        Assert.True(session.IsPty);
        Assert.True(session.SupportsViewportResize);
        session.Resize(121, 42);
        session.Resize(-1, 0);
        Assert.Equal((121, 42), Assert.Single(launched!.Sizes));
        await session.WriteBytesAsync([0x03], stop.Token);
        Assert.Equal(new byte[] { 0x03 }, Assert.Single(launched.Writes));
        launched.Exit(17);
        Assert.Equal(17, await session.Completion.WaitAsync(stop.Token));
        var line = session.Buffer.ExtractText(0, 0, 0, 20, 0);
        Assert.Contains("remote prompt>", line);
        Assert.DoesNotContain("unverified", line);
        Assert.DoesNotContain("LC-PTY", line);
    }

    [LinuxNativeBrokerFact]
    public async Task NativeBrokerDrivesTheCheckedSshPathWithoutContactingARealHost()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var baseFolder = new DirectoryInfo(AppContext.BaseDirectory);
        while (baseFolder is not null && !File.Exists(Path.Combine(baseFolder.FullName, "LiberCode.sln")))
            baseFolder = baseFolder.Parent;
        Assert.NotNull(baseFolder);
        var source = Path.Combine(baseFolder.FullName, "src", "LiberCode.Core", "Terminal", "Native", "pty-broker.c");
        var broker = Path.Combine(_root.FullName, "pty");
        var compile = new ProcessStartInfo("/usr/bin/cc") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var arg in new[] { "-std=c11", "-Wall", "-Wextra", "-Werror", source, "-lutil", "-o", broker })
            compile.ArgumentList.Add(arg);
        using (var cc = Process.Start(compile)!)
        {
            var errors = await cc.StandardError.ReadToEndAsync(deadline.Token);
            await cc.WaitForExitAsync(deadline.Token);
            Assert.True(cc.ExitCode == 0, errors);
        }

        var fake = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "fake-ssh"), """
            #!/bin/sh
            while test "$#" -gt 1; do shift; done
            exec /bin/sh -c "$1"
            """);
        var checkout = _root.CreateSubdirectory("checkout '$ literal; directory").FullName;
        var plan = ControlledSshPtyPlan.Prepare(fake, _root.FullName, "registered-fixture", checkout, registered: true);
        Assert.NotNull(plan);
        using var session = await InteractivePtySession.StartControlledSshAsync("native-fixture", plan, new(),
            start =>
            {
                start.Environment["ENV"] = "/dev/null";
                start.Environment["PS1"] = "";
                return MacPtyTransport.StartWithBroker(broker, start, 82, 24);
            }, deadline.Token);
        Assert.Equal(InteractiveTerminalKind.SshPty, session.Kind);

        await session.WriteCommandAsync("""printf '%s' "$PWD" > cwd; stty size > initial; touch started""", deadline.Token);
        await WaitForFile("started");
        Assert.Equal(checkout, await File.ReadAllTextAsync(Path.Combine(checkout, "cwd"), deadline.Token));
        Assert.Equal("24 82", (await File.ReadAllTextAsync(Path.Combine(checkout, "initial"), deadline.Token)).Trim());

        await session.WriteCommandAsync(
            """/bin/sh -c 'trap "stty size > resized" WINCH; trap "exit 42" INT; touch foreground; while :; do sleep 1; done'; echo $? > interrupt""",
            deadline.Token);
        await WaitForFile("foreground");
        session.Resize(112, 39);
        await WaitForFile("resized", "39 112");
        await session.WriteBytesAsync([0x03], deadline.Token);
        await WaitForFile("interrupt", "42");
        await session.WriteCommandAsync("exit 23", deadline.Token);
        Assert.Equal(23, await session.Completion.WaitAsync(deadline.Token));

        async Task WaitForFile(string file, string? contents = null)
        {
            var path = Path.Combine(checkout, file);
            while (!File.Exists(path) || contents is not null &&
                   (await File.ReadAllTextAsync(path, deadline.Token)).Trim() != contents)
                await Task.Delay(15, deadline.Token);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("wrong-challenge")]
    [InlineData("unbounded-banner")]
    public async Task DeniedOrIncorrectRemoteProofNeverBecomesAnInteractiveSession(string scenario)
    {
        var plan = Prepare(true, "registered", "/opt/checkout")!;
        CapturedTransport? launched = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await Assert.ThrowsAsync<ControlledSshPtyException>(() => InteractivePtySession.StartControlledSshAsync(
            "fixture", plan, new(), _ =>
            {
                string banner = scenario == "unbounded-banner" ? new('x', 70_000) : scenario;
                return launched = new(Encoding.ASCII.GetBytes(banner), 4096);
            }, stop.Token));
        Assert.True(launched!.Disposed);
        Assert.Empty(launched.Writes);
    }

    [Fact]
    public async Task HandshakeTimeoutClosesSilentLocalTransport()
    {
        var plan = Prepare(true, "registered", "/opt/checkout")!;
        var captured = new CapturedTransport([], 1, silent: true);
        var failure = await Assert.ThrowsAsync<ControlledSshPtyException>(() => InteractivePtySession.StartControlledSshAsync(
            "fixture", plan, new(), _ => captured, CancellationToken.None, TimeSpan.FromMilliseconds(150)));
        Assert.Equal(ControlledSshPtyFailure.Timeout, failure.Failure);
        Assert.True(captured.Disposed);
        Assert.Empty(captured.Writes);
    }

    [Theory]
    [InlineData(73, ControlledSshPtyFailure.DirectoryUnavailable)]
    [InlineData(74, ControlledSshPtyFailure.PseudoterminalRefused)]
    [InlineData(255, ControlledSshPtyFailure.ConnectionFailed)]
    public async Task RemoteStartupExitExposesActionableFailureWithoutOpeningATabSession(int code, ControlledSshPtyFailure expected)
    {
        var plan = Prepare(true, "registered", "/opt/checkout")!;
        var captured = new CapturedTransport([], 1);
        captured.Exit(code);
        var failure = await Assert.ThrowsAsync<ControlledSshPtyException>(() => InteractivePtySession.StartControlledSshAsync(
            "fixture", plan, new(), _ => captured, CancellationToken.None));
        Assert.Equal(expected, failure.Failure);
        Assert.True(captured.Disposed);
        Assert.Empty(captured.Writes);
    }

    [Theory]
    [InlineData(false, "registered", "/safe")]
    [InlineData(true, "-oProxyCommand=other", "/safe")]
    [InlineData(true, "fixture host", "/safe")]
    [InlineData(true, "registered", "~/not-an-explicit-checkout")]
    [InlineData(true, "registered", "/work/../other")]
    [InlineData(true, "registered", "/unsafe\ncommand")]
    public void RegistrationAndLiteralTargetAreRequired(bool registered, string host, string directory) =>
        Assert.Null(Prepare(registered, host, directory));

    private ControlledSshPtyPlan? Prepare(bool registered, string host, string directory) =>
        ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, _root.FullName, host, directory, registered);

    private static string ExtractChallenge(string command)
    {
        var token = Regex.Match(command, "LC-PTY-[0-9A-F]{32}-END").Value;
        Assert.NotEmpty(token);
        return token;
    }

    private sealed class CapturedTransport(byte[] output, int chunk, bool silent = false) : ITerminalPtyTransport
    {
        private readonly TaskCompletionSource<int?> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Stream Output { get; } = new FragmentedStream(output, chunk, silent);
        public Task<int?> Completion => _exit.Task;
        public List<(int Columns, int Rows)> Sizes { get; } = [];
        public List<byte[]> Writes { get; } = [];
        public bool Disposed { get; private set; }
        public void Exit(int code) => _exit.TrySetResult(code);
        public ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            Writes.Add(bytes.ToArray());
            return ValueTask.CompletedTask;
        }
        public void Resize(int columns, int rows) => Sizes.Add((columns, rows));
        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            Output.Dispose();
            _exit.TrySetResult(null);
        }

        private sealed class FragmentedStream(byte[] bytes, int maxChunk, bool silent) : MemoryStream(bytes)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (silent) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, maxChunk)], cancellationToken);
            }
        }
    }

    private sealed class LinuxNativeBrokerFactAttribute : FactAttribute
    {
        public LinuxNativeBrokerFactAttribute()
        {
            if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/cc"))
                Skip = "Requires a local Linux C toolchain for the actual PTY broker.";
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
