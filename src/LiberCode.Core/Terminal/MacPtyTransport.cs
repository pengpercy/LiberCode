using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace LiberCode.Core.Terminal;

/// <summary>
/// macOS native PTY, allocated by a packaged, single-threaded broker rather
/// than forking a managed/NativeAOT process. Linux can use the same broker for
/// SSH; the existing Linux local terminal is not routed here.
/// </summary>
internal sealed class MacPtyTransport : ITerminalPtyTransport
{
    private const string BrokerName = "libercode-pty-broker";
    private const int MaxInput = 4096;
    private const int MaxDimension = 1000;
    private static string BrokerPath => Path.Combine(AppContext.BaseDirectory, BrokerName);

    private readonly Process _broker;
    private readonly Stream _input;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly Channel<(int Columns, int Rows)> _sizes =
        Channel.CreateBounded<(int, int)>(new BoundedChannelOptions(1)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task _resizePump;
    private int _disposed;

    public static bool IsAvailable => (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) && File.Exists(BrokerPath);

    public Stream Output { get; }
    public Task<int?> Completion { get; }

    private MacPtyTransport(Process broker, Stream output)
    {
        _broker = broker;
        _input = broker.StandardInput.BaseStream;
        Output = output;
        _ = DiscardDiagnosticsAsync(broker.StandardError.BaseStream);
        Completion = ObserveExitAsync();
        _resizePump = PumpSizesAsync();
    }

    public static ProcessStartInfo CreateLoginStartInfo(string workingDirectory)
    {
        // Accept only the path of an executable. The broker receives it as
        // a single filename, never a shell command.
        var preferred = Environment.GetEnvironmentVariable(InteractivePtySession.ConfiguredShellVariable)?.Trim();
        var ambient = Environment.GetEnvironmentVariable("SHELL");
        var explicitShell = preferred is not null && InteractivePtySession.IsExecutableUnixShell(preferred) ? preferred : null;
        var shell = explicitShell ?? (ambient is not null && InteractivePtySession.IsExecutableUnixShell(ambient) ? ambient
            : InteractivePtySession.IsExecutableUnixShell("/bin/zsh") ? "/bin/zsh" : "/bin/sh");
        var start = new ProcessStartInfo(shell) { WorkingDirectory = workingDirectory };
        start.Environment["SHELL"] = shell;
        var executableName = Path.GetFileName(shell);
        // The ambient login shell keeps its original startup contract. An
        // override may instead be a wrapper with no shell-style flags.
        if (explicitShell is null || executableName is "sh" or "bash" or "zsh" or "dash" or "ash" or
            "fish" or "ksh" or "mksh" or "csh" or "tcsh")
            start.ArgumentList.Add("-l");
        if (executableName == "zsh")
        {
            start.ArgumentList.Add("+o");
            start.ArgumentList.Add("prompt_sp");
        }
        return start;
    }

    public static MacPtyTransport Start(ProcessStartInfo command, int columns, int rows)
    {
        if (!IsAvailable) throw new TerminalLaunchException();
        return StartWithBroker(BrokerPath, command, columns, rows);
    }

    // Same production protocol with a broker compiled for the Linux fixture.
    internal static MacPtyTransport StartWithBroker(string brokerPath, ProcessStartInfo command, int columns, int rows)
    {
        if ((!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) ||
            !Path.IsPathFullyQualified(brokerPath) || !File.Exists(brokerPath) ||
            !Path.IsPathFullyQualified(command.FileName) || command.Arguments.Length > 0 ||
            !Path.IsPathFullyQualified(command.WorkingDirectory) || !Directory.Exists(command.WorkingDirectory))
            throw new TerminalLaunchException();

        var start = new ProcessStartInfo(brokerPath)
        {
            WorkingDirectory = command.WorkingDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        start.Environment.Clear();
        foreach (var (key, value) in command.Environment) start.Environment[key] = value;
        start.ArgumentList.Add(BoundDimension(columns).ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(BoundDimension(rows).ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(command.FileName);
        foreach (var argument in command.ArgumentList) start.ArgumentList.Add(argument);

        Process? broker = null;
        try
        {
            broker = Process.Start(start) ?? throw new TerminalLaunchException();
            var stream = broker.StandardOutput.BaseStream;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var magic = new byte[4];
            stream.ReadExactlyAsync(magic, deadline.Token).AsTask().GetAwaiter().GetResult();
            if (!magic.AsSpan().SequenceEqual("LCP1"u8)) throw new TerminalLaunchException();
            return new(broker, stream);
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or
                                     ArgumentException or NotSupportedException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (broker is not null)
            {
                StopAndReap(broker);
                broker.Dispose();
            }
            if (error is TerminalLaunchException) throw;
            throw new TerminalLaunchException(error);
        }
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        for (var offset = 0; offset < bytes.Length;)
        {
            var length = Math.Min(MaxInput, bytes.Length - offset);
            var packet = new byte[5 + length];
            packet[0] = 1;
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1, 4), length);
            bytes.Span.Slice(offset, length).CopyTo(packet.AsSpan(5));
            await SendPacketAsync(packet, token).ConfigureAwait(false);
            offset += length;
        }
    }

    // Resize is UI-thread safe; only retain the newest outstanding geometry.
    public void Resize(int columns, int rows) => _sizes.Writer.TryWrite((BoundDimension(columns), BoundDimension(rows)));

    private async Task PumpSizesAsync()
    {
        try
        {
            await foreach (var size in _sizes.Reader.ReadAllAsync(_lifetime.Token).ConfigureAwait(false))
            {
                var packet = new byte[9];
                packet[0] = 2;
                BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(1, 4), 4);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(5, 2), (ushort)size.Columns);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(7, 2), (ushort)size.Rows);
                await SendPacketAsync(packet, _lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private async Task SendPacketAsync(byte[] packet, CancellationToken token)
    {
        await _writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            // Never cancel part of a frame then allow another writer to attach
            // to its tail. Only shutdown can interrupt an in-flight packet.
            await _input.WriteAsync(packet, _lifetime.Token).ConfigureAwait(false);
            await _input.FlushAsync(_lifetime.Token).ConfigureAwait(false);
        }
        finally { _writer.Release(); }
    }

    private static async Task DiscardDiagnosticsAsync(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private async Task<int?> ObserveExitAsync()
    {
        try
        {
            await _broker.WaitForExitAsync().ConfigureAwait(false);
            return Volatile.Read(ref _disposed) == 0 ? _broker.ExitCode : null;
        }
        catch (InvalidOperationException) when (Volatile.Read(ref _disposed) != 0) { return null; }
    }

    private static int BoundDimension(int value) => Math.Clamp(value, 1, MaxDimension);

    private static void StopAndReap(Process broker)
    {
        // EOF asks the native helper to SIGHUP the PTY foreground group
        // and reap its direct child. Tree kill is only a bounded fallback.
        try { broker.StandardInput.Close(); }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
        try
        {
            if (broker.WaitForExit(650)) return;
            broker.Kill(entireProcessTree: true);
            _ = broker.WaitForExit(300);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _sizes.Writer.TryComplete();
        _lifetime.Cancel();
        StopAndReap(_broker);
        _broker.Dispose();
        _ = _resizePump.ContinueWith(_ => _lifetime.Dispose(),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
