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
    RedirectedStandardStreams
}

/// <summary>
/// Cross-platform persistent line-oriented shell session for the bottom TerminalDrawer.
/// Zero reflection, 100% NativeAOT compatible.
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly Process _process;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;
    private readonly SemaphoreSlim _writeGate = new(1);

    /// <summary>The local process transport, regardless of shell or SSH launch arguments. Querying it does not start a process.</summary>
    public static TerminalTransport Transport => TerminalTransport.RedirectedStandardStreams;

    public string Id { get; }
    public string WorkingDirectory { get; }
    public event Action<string>? OutputReceived;

    /// <summary>Actual shell exit code after redirected output is drained, or null for intentional disposal.</summary>
    public Task<int?> Completion { get; }

    public TerminalSession(string id, string workingDirectory, ProcessStartInfo? launch = null, Action<string>? initialOutputReceiver = null)
    {
        Id = id;
        WorkingDirectory = launch is not null || Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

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

    private async Task PumpStreamAsync(StreamReader reader, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && await reader.ReadLineAsync(ct) is { } line)
            {
                if (!ct.IsCancellationRequested) OutputReceived?.Invoke(line);
            }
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
