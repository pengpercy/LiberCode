using LiberCode.Core.Preview;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Terminal;

/// <summary>The shell process was never created; no exit code is available.</summary>
public sealed class TerminalLaunchException(Exception? innerException = null)
    : InvalidOperationException("The terminal process could not be started.", innerException);

public enum TerminalTransport
{
    /// <summary>Redirected standard input, output, and error, without a pseudoterminal.</summary>
    RedirectedStandardStreams,
    /// <summary>Verified, opted-in local shell through the Linux util-linux PTY adapter.</summary>
    LocalLinuxPseudoterminal
}

public enum TerminalInterruptResult
{
    Sent,
    Unsupported,
    Exited,
    Disposed,
    InputUnavailable
}

/// <summary>
/// Cross-platform persistent line-oriented shell session for the bottom TerminalDrawer.
/// Zero reflection, 100% NativeAOT compatible.
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private static readonly byte[] InterruptByte = [0x03];
    private readonly Process _process;

    public PreviewTerminalOwner? PinLocalPreviewOwner()
    {
        if (!LocalPreviewPorts.IsSupported || Volatile.Read(ref _disposed) != 0) return null;
        try
        {
            if (_process.HasExited) return null;
            var owner = LocalPreviewPorts.Pin(_process.Id);
            return _process.HasExited ? null : owner;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private readonly CancellationTokenSource _cts = new();
    private int _disposed;
    private readonly SemaphoreSlim _writeGate = new(1);

    /// <summary>The default process transport. Querying it does not start a shell.</summary>
    public static TerminalTransport Transport => TerminalTransport.RedirectedStandardStreams;

    public TerminalTransport ActiveTransport { get; }
    public bool SupportsInterrupt => ActiveTransport == TerminalTransport.LocalLinuxPseudoterminal;
    // Neither current transport has a validated viewport resize channel.
    public bool SupportsViewportResize => false;

    public string Id { get; }
    public string WorkingDirectory { get; }
    public event Action<string>? OutputReceived;

    /// <summary>Actual shell exit code after redirected output is drained, or null for intentional disposal.</summary>
    public Task<int?> Completion { get; }

    public TerminalSession(string id, string workingDirectory, ProcessStartInfo? launch = null, Action<string>? initialOutputReceiver = null)
        : this(id, workingDirectory, launch, initialOutputReceiver, TerminalTransport.RedirectedStandardStreams) { }

    public static TerminalSession StartLocalLinuxPty(string id, LocalLinuxPtyLaunchPlan plan,
        Action<string>? initialOutputReceiver = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new(id, plan.WorkingDirectory, plan.CreateStartInfo(), initialOutputReceiver,
            TerminalTransport.LocalLinuxPseudoterminal);
    }

    private TerminalSession(string id, string workingDirectory, ProcessStartInfo? launch, Action<string>? initialOutputReceiver,
        TerminalTransport transport)
    {
        Id = id;
        ActiveTransport = transport;
        WorkingDirectory = workingDirectory;

        var (shell, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", "/Q")
            : (File.Exists("/bin/zsh") ? "/bin/zsh" : "/bin/sh", "-f -s");
        var psi = launch ?? new ProcessStartInfo(shell, args) { WorkingDirectory = WorkingDirectory };
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.UTF8;
        psi.CreateNoWindow = true;

        // Attach the first listener before starting the pumps: an SSH failure
        // or a fast-exiting shell can write and terminate during construction.
        OutputReceived = initialOutputReceiver;
        try
        {
            if (launch is null && (!Path.IsPathFullyQualified(WorkingDirectory) || !Directory.Exists(WorkingDirectory)))
                throw new DirectoryNotFoundException("The requested terminal working directory is unavailable.");
            _process = Process.Start(psi) ?? throw new TerminalLaunchException();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or ArgumentException or
            NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _cts.Dispose();
            _writeGate.Dispose();
            if (error is TerminalLaunchException) throw;
            throw new TerminalLaunchException(error);
        }
        var output = PumpStreamAsync(_process.StandardOutput, _cts.Token);
        var errors = PumpStreamAsync(_process.StandardError, _cts.Token);
        Completion = ObserveExitAsync(output, errors, _cts.Token);
    }

    private async Task<int?> ObserveExitAsync(Task output, Task errors, CancellationToken ct)
    {
        try
        {
            await _process.WaitForExitAsync(ct).ConfigureAwait(false);
            var exitCode = _process.ExitCode;
            try
            {
                // A detached descendant can keep a redirected pipe open even after
                // the shell exits. Drain normal trailing output without waiting forever.
                await Task.WhenAll(output, errors).WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _cts.Cancel();
            }

            return Volatile.Read(ref _disposed) == 0 ? exitCode : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (InvalidOperationException) when (Volatile.Read(ref _disposed) != 0) { return null; }
    }

    public async Task WriteCommandAsync(string command, CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_process.HasExited)
                throw new InvalidOperationException("The shell session has exited.");
            await _process.StandardInput.WriteLineAsync(command.AsMemory(), ct);
            await _process.StandardInput.FlushAsync(ct);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Sends the Ctrl+C input byte to this session's verified PTY wrapper only.
    /// Sent means the byte was delivered to transport, not that a foreground
    /// program was interrupted: terminal modes and signal handling can differ.
    /// Never terminates a process or writes a byte to redirected shell/SSH pipes.
    /// </summary>
    public async Task<TerminalInterruptResult> TrySendInterruptAsync(CancellationToken ct = default)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return TerminalInterruptResult.Disposed;
            if (_process.HasExited) return TerminalInterruptResult.Exited;
            if (!SupportsInterrupt) return TerminalInterruptResult.Unsupported;

            try
            {
                // Serialize with ordinary lines, but do not append a newline.
                // Only the attached terminal discipline can interpret ETX.
                var input = _process.StandardInput.BaseStream;
                await input.WriteAsync(InterruptByte.AsMemory(), ct).ConfigureAwait(false);
                await input.FlushAsync(ct).ConfigureAwait(false);
                return TerminalInterruptResult.Sent;
            }
            catch (IOException)
            {
                if (Volatile.Read(ref _disposed) != 0) return TerminalInterruptResult.Disposed;
                return _process.HasExited ? TerminalInterruptResult.Exited : TerminalInterruptResult.InputUnavailable;
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task PumpStreamAsync(StreamReader reader, CancellationToken ct)
    {
        try
        {
            await TerminalOutputReader.PumpAsync(reader, line => OutputReceived?.Invoke(line), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch { }
        _writeGate.Wait();
        try
        {
            _process.Dispose();
            _cts.Dispose();
        }
        finally
        {
            _writeGate.Release();
        }
    }
}
