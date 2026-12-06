using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Terminal;

/// <summary>
/// Interactive PTY-backed terminal session feeding a <see cref="VtScreenBuffer"/>.
/// Uses native macOS/Linux <c>script</c> PTY allocation (100% thread-safe &amp; NativeAOT-safe)
/// so the user's real login shell (zsh/bash, oh-my-zsh, Tab completion, autosuggestions, colors)
/// works out of the box without unsafe fork() inside the .NET runtime.
/// </summary>
public sealed class InteractivePtySession : IDisposable
{
    private readonly Process _process;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeGate = new(1);
    private int _disposed;

    public string Id { get; }
    public string WorkingDirectory { get; }
    public VtScreenBuffer Buffer { get; }
    public bool IsPty { get; }
    public Task<int?> Completion { get; }

    public InteractivePtySession(string id, string workingDirectory, ProcessStartInfo? customLaunch = null, int cols = 110, int rows = 32, VtScreenBuffer? buffer = null)
    {
        Id = id;
        WorkingDirectory = customLaunch is not null || Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Buffer = buffer ?? new VtScreenBuffer(cols, rows);
        Buffer.ResponseRequested += OnBufferResponseRequested;

        var (psi, isPty) = customLaunch is not null
            ? (ConfigureCustom(customLaunch), false)
            : CreateInteractiveShellStartInfo(WorkingDirectory, cols, rows);
        IsPty = isPty;

        try
        {
            _process = Process.Start(psi) ?? throw new TerminalLaunchException();
        }
        catch (Exception error)
        {
            Buffer.ResponseRequested -= OnBufferResponseRequested;
            _cts.Dispose();
            _writeGate.Dispose();
            throw new TerminalLaunchException(error);
        }

        var stdoutPump = PumpRawStreamAsync(_process.StandardOutput.BaseStream, _cts.Token);
        var stderrPump = PumpRawStreamAsync(_process.StandardError.BaseStream, _cts.Token);
        Completion = ObserveExitAsync(stdoutPump, stderrPump, _cts.Token);
    }

    private static ProcessStartInfo ConfigureCustom(ProcessStartInfo psi)
    {
        psi.UseShellExecute = false;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.CreateNoWindow = true;
        return psi;
    }

    private static (ProcessStartInfo Psi, bool IsPty) CreateInteractiveShellStartInfo(string cwd, int cols, int rows)
    {
        if (OperatingSystem.IsMacOS() && File.Exists("/usr/bin/script"))
        {
            var shell = Environment.GetEnvironmentVariable("SHELL");
            if (string.IsNullOrWhiteSpace(shell) || !File.Exists(shell))
                shell = File.Exists("/bin/zsh") ? "/bin/zsh" : "/bin/sh";

            var psi = new ProcessStartInfo("/usr/bin/script")
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-q");
            psi.ArgumentList.Add("/dev/null");
            psi.ArgumentList.Add(shell);
            psi.ArgumentList.Add("-l");
            if (string.Equals(Path.GetFileName(shell), "zsh", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("+o");
                psi.ArgumentList.Add("prompt_sp");
            }
            ApplyTerminalEnvironment(psi, cols, rows);
            return (psi, true);
        }

        if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/script"))
        {
            var shell = Environment.GetEnvironmentVariable("SHELL");
            if (string.IsNullOrWhiteSpace(shell) || !File.Exists(shell))
                shell = File.Exists("/bin/bash") ? "/bin/bash" : "/bin/sh";

            var psi = new ProcessStartInfo("/usr/bin/script")
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-q");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add($"{shell} -l");
            psi.ArgumentList.Add("/dev/null");
            ApplyTerminalEnvironment(psi, cols, rows);
            return (psi, true);
        }

        var winShell = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";
        var fallback = new ProcessStartInfo(winShell)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        ApplyTerminalEnvironment(fallback, cols, rows);
        return (fallback, false);
    }

    private static void ApplyTerminalEnvironment(ProcessStartInfo psi, int cols, int rows)
    {
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLORTERM"] = "truecolor";
        psi.Environment["TERM_PROGRAM"] = "LiberCode";
        psi.Environment["PROMPT_EOL_MARK"] = "";
        psi.Environment["COLUMNS"] = cols.ToString();
        psi.Environment["LINES"] = rows.ToString();
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LANG")))
            psi.Environment["LANG"] = "en_US.UTF-8";
    }

    public void Resize(int cols, int rows) => Buffer.Resize(cols, rows);

    public async Task WriteBytesAsync(byte[] data, CancellationToken ct = default)
    {
        if (data.Length == 0 || Volatile.Read(ref _disposed) != 0) return;
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || _process.HasExited) return;
            var stream = _process.StandardInput.BaseStream;
            await stream.WriteAsync(data, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch { /* Ignore broken pipe on exit */ }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task WriteTextAsync(string text, CancellationToken ct = default) =>
        string.IsNullOrEmpty(text) ? Task.CompletedTask : WriteBytesAsync(Encoding.UTF8.GetBytes(text), ct);

    public Task WriteCommandAsync(string command, CancellationToken ct = default) =>
        WriteTextAsync(command + "\r", ct);

    private void OnBufferResponseRequested(byte[] response)
    {
        _ = Task.Run(() => WriteBytesAsync(response));
    }

    private async Task PumpRawStreamAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read <= 0) break;
                Buffer.Feed(buffer.AsSpan(0, read));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task<int?> ObserveExitAsync(Task stdoutPump, Task stderrPump, CancellationToken ct)
    {
        try
        {
            await _process.WaitForExitAsync(ct).ConfigureAwait(false);
            var exitCode = _process.ExitCode;
            try
            {
                await Task.WhenAll(stdoutPump, stderrPump).WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Buffer.ResponseRequested -= OnBufferResponseRequested;
        _cts.Cancel();
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch { }
        _process.Dispose();
        _cts.Dispose();
        _writeGate.Dispose();
    }
}
