using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Terminal;

/// <summary>
/// Cross-platform persistent interactive shell session for the bottom TerminalDrawer.
/// Zero reflection, 100% NativeAOT compatible.
/// </summary>
public sealed class TerminalSession : IDisposable
{
    private readonly Process _process;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public string Id { get; }
    public string WorkingDirectory { get; }
    public event Action<string>? OutputReceived;

    public TerminalSession(string id, string workingDirectory)
    {
        Id = id;
        WorkingDirectory = Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var (shell, args) = OperatingSystem.IsWindows()
            ? ("cmd.exe", "/Q")
            : (File.Exists("/bin/zsh") ? "/bin/zsh" : "/bin/sh", "-f -s");

        var psi = new ProcessStartInfo(shell, args)
        {
            WorkingDirectory = WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };

        _process = Process.Start(psi) ?? throw new InvalidOperationException($"Unable to start shell: {shell}");
        _ = PumpStreamAsync(_process.StandardOutput, _cts.Token);
        _ = PumpStreamAsync(_process.StandardError, _cts.Token);
    }

    public async Task WriteCommandAsync(string command, CancellationToken ct = default)
    {
        if (_disposed || _process.HasExited) return;
        await _process.StandardInput.WriteLineAsync(command.AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);
    }

    private async Task PumpStreamAsync(StreamReader reader, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && await reader.ReadLineAsync(ct) is { } line)
            {
                OutputReceived?.Invoke(line);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch { }
        _process.Dispose();
        _cts.Dispose();
    }
}
