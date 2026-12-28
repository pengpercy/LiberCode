using LiberCode.Core.Preview;
using LiberCode.Core.Processes;
using System.Diagnostics;
using System.Text;

namespace LiberCode.Core.Terminal;

public enum InteractiveTerminalKind { Redirected, LocalScriptPty, MacPty, WindowsConPty, SshPty, LinuxNativePty }

/// <summary>
/// Interactive terminal feeding a <see cref="VtScreenBuffer"/>. A native
/// controlled transport has actual resize support; redirected and legacy
/// script sessions never advertise that capability.
/// </summary>
public sealed class InteractivePtySession : IDisposable
{
    internal const string ConfiguredShellVariable = "LIBERCODE_TERMINAL_SHELL";

    private readonly Process? _process;
    private readonly ITerminalPtyTransport? _native;
    private readonly NativeStartupInputGate? _startupInput;

    public PreviewTerminalOwner? PinLocalPreviewOwner()
    {
        if (!LocalPreviewPorts.IsSupported || Volatile.Read(ref _disposed) != 0) return null;
        if (Kind == InteractiveTerminalKind.LinuxNativePty && _native is MacPtyTransport local)
        {
            if (local.RunningBrokerPid is not { } root) return null;
            var owner = LocalPreviewPorts.Pin(root);
            return local.RunningBrokerPid == root ? owner : null;
        }
        if (_process is not { } process) return null;
        try
        {
            if (process.HasExited) return null;
            var owner = LocalPreviewPorts.Pin(process.Id);
            return process.HasExited ? null : owner;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeGate = new(1);
    private int _disposed;

    public string Id { get; }
    public string WorkingDirectory { get; }
    public VtScreenBuffer Buffer { get; }
    public InteractiveTerminalKind Kind { get; }
    public bool IsPty => Kind != InteractiveTerminalKind.Redirected;
    public bool SupportsViewportResize => _native is not null;
    public static bool CanStartControlledSsh => OperatingSystem.IsWindows()
        ? WindowsConPtyTransport.IsAvailable : MacPtyTransport.IsAvailable;
    public Task<int?> Completion { get; }

    public InteractivePtySession(string id, string workingDirectory, ProcessStartInfo? customLaunch = null, int cols = 110, int rows = 32, VtScreenBuffer? buffer = null)
    {
        Id = id;
        WorkingDirectory = workingDirectory;
        Buffer = buffer ?? new VtScreenBuffer(cols, rows);
        Buffer.ResponseRequested += OnBufferResponseRequested;
        try
        {
            if (customLaunch is null && (!Path.IsPathFullyQualified(WorkingDirectory) || !Directory.Exists(WorkingDirectory)))
                throw new DirectoryNotFoundException("The requested terminal working directory is unavailable.");
            if (customLaunch is null && OperatingSystem.IsWindows())
            {
                var nativeStart = WindowsConPtyTransport.LocalShell(WorkingDirectory,
                    Environment.GetEnvironmentVariable(ConfiguredShellVariable));
                ApplyTerminalEnvironment(nativeStart, cols, rows);
                _native = WindowsConPtyTransport.Start(nativeStart, cols, rows);
                Kind = InteractiveTerminalKind.WindowsConPty;
                Completion = ObserveNativeExitAsync(_native, _cts.Token);
                return;
            }
            if (customLaunch is null && OperatingSystem.IsMacOS())
            {
                var nativeStart = MacPtyTransport.CreateLoginStartInfo(WorkingDirectory, cols, rows);
                _native = MacPtyTransport.Start(nativeStart, cols, rows);
                Kind = InteractiveTerminalKind.MacPty;
                Completion = ObserveNativeExitAsync(_native, _cts.Token);
                return;
            }
            if (customLaunch is null && MacPtyTransport.CanStartFramedLinux)
            {
                var nativeStart = CreateNativeLinuxShellStartInfo(WorkingDirectory);
                ApplyTerminalEnvironment(nativeStart, cols, rows);
                var local = MacPtyTransport.StartFramedLinux(nativeStart, cols, rows);
                _native = local;
                _startupInput = new(local.ProbeInputModeAsync, WriteStartupInputAsync, _cts.Token);
                Kind = InteractiveTerminalKind.LinuxNativePty;
                Completion = ObserveNativeExitAsync(_native, _cts.Token);
                return;
            }
            var (psi, isPty) = customLaunch is not null
                ? (ConfigureCustom(customLaunch), false) : CreateInteractiveShellStartInfo(WorkingDirectory, cols, rows);
            Kind = isPty ? InteractiveTerminalKind.LocalScriptPty : InteractiveTerminalKind.Redirected;
            _process = Process.Start(psi) ?? throw new TerminalLaunchException();
            var stdoutPump = PumpRawStreamAsync(_process.StandardOutput.BaseStream, _cts.Token);
            var stderrPump = PumpRawStreamAsync(_process.StandardError.BaseStream, _cts.Token);
            Completion = ObserveExitAsync(_process, stdoutPump, stderrPump, _cts.Token);
        }
        catch (Exception error)
        {
            Buffer.ResponseRequested -= OnBufferResponseRequested;
            _native?.Dispose();
            _process?.Dispose();
            _cts.Dispose();
            _writeGate.Dispose();
            throw new TerminalLaunchException(error);
        }
    }

    private InteractivePtySession(string id, ControlledSshPtyPlan plan, ITerminalPtyTransport native,
        byte[] remaining, VtScreenBuffer buffer)
    {
        Id = id;
        WorkingDirectory = plan.Directory;
        Buffer = buffer;
        _native = native;
        Kind = InteractiveTerminalKind.SshPty;
        Buffer.ResponseRequested += OnBufferResponseRequested;
        if (remaining.Length > 0) Buffer.Feed(remaining);
        Completion = ObserveNativeExitAsync(_native, _cts.Token);
    }

    public static async Task<InteractivePtySession> StartControlledSshAsync(string id, ControlledSshPtyPlan plan,
        int cols, int rows, VtScreenBuffer buffer, CancellationToken token = default)
    {
        if (!CanStartControlledSsh) throw new TerminalLaunchException(new PlatformNotSupportedException());
        return await StartControlledSshAsync(id, plan, buffer, start => OperatingSystem.IsWindows()
            ? WindowsConPtyTransport.Start(start, cols, rows)
            : MacPtyTransport.Start(start, cols, rows), token).ConfigureAwait(false);
    }

    internal static async Task<InteractivePtySession> StartControlledSshAsync(string id, ControlledSshPtyPlan plan,
        VtScreenBuffer buffer, Func<ProcessStartInfo, ITerminalPtyTransport> start, CancellationToken token,
        TimeSpan? timeout = null)
    {
        var connection = await plan.ConnectAsync(start, token, timeout).ConfigureAwait(false);
        try { return new(id, plan, connection.Transport, connection.Remaining, buffer); }
        catch
        {
            connection.Transport.Dispose();
            throw;
        }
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

    private static string ResolveLinuxShell()
    {
        var preferred = Environment.GetEnvironmentVariable(ConfiguredShellVariable)?.Trim();
        var requested = Environment.GetEnvironmentVariable("SHELL");
        return preferred is not null && IsExecutableUnixShell(preferred) ? preferred
            : requested is not null && IsExecutableUnixShell(requested) ? requested
            : IsExecutableUnixShell("/bin/bash") ? "/bin/bash" : "/bin/sh";
    }

    private static ProcessStartInfo CreateNativeLinuxShellStartInfo(string cwd)
    {
        var shell = ResolveLinuxShell();
        var result = new ProcessStartInfo(shell) { WorkingDirectory = cwd };
        result.Environment["SHELL"] = shell;
        switch (Path.GetFileName(shell))
        {
            case "bash": break;
            case "zsh":
                result.ArgumentList.Add("-o");
                result.ArgumentList.Add("nopromptsp");
                break;
            default:
                result.ArgumentList.Add("-l");
                break;
        }
        return result;
    }

    private static (ProcessStartInfo Psi, bool IsPty) CreateInteractiveShellStartInfo(string cwd, int cols, int rows)
    {
        if (OperatingSystem.IsLinux() && File.Exists("/usr/bin/script"))
        {
            var shell = ResolveLinuxShell();
            // script takes command text, not an argument vector. Use a fixed
            // POSIX interpreter and preserve the selected shell's exact path.
            var quotedShell = "'" + shell.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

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
            // Match the native Linux session defaults for these standard shells.
            // Unknown configured shells retain the existing login behavior.
            var shellArguments = Path.GetFileName(shell) switch
            {
                "bash" => "",
                "zsh" => " -o nopromptsp",
                _ => " -l"
            };
            psi.ArgumentList.Add("SHELL=" + quotedShell + " exec " + quotedShell + shellArguments);
            psi.ArgumentList.Add("/dev/null");
            ApplyTerminalEnvironment(psi, cols, rows);
            psi.Environment["SHELL"] = "/bin/sh";
            return (psi, true);
        }

        var fallback = new ProcessStartInfo("/bin/sh")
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

    internal static bool IsExecutableUnixShell(string path)
    {
        if ((!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) || !Path.IsPathFullyQualified(path) ||
            path.Any(char.IsControl) || !File.Exists(path)) return false;

        try
        {
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & execute) != 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void ApplyTerminalEnvironment(ProcessStartInfo psi, int cols, int rows)
    {
        ApplyTerminalDefaults(psi, cols, rows);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LANG")))
            psi.Environment["LANG"] = "en_US.UTF-8";
    }

    internal static void ApplyTerminalDefaults(ProcessStartInfo psi, int cols, int rows)
    {
        AppImageChildEnvironment.StripInherited(psi.Environment, OperatingSystem.IsLinux());
        // This PTY is independent of whichever multiplexer launched the GUI.
        // Keep ordinary user configuration, but do not claim an unrelated session.
        foreach (var key in new[] { "TMUX", "TMUX_PANE", "ZELLIJ", "ZELLIJ_SESSION_NAME" })
            psi.Environment.Remove(key);
        psi.Environment["TERM"] = "xterm-256color";
        psi.Environment["COLORTERM"] = "truecolor";
        psi.Environment["TERM_PROGRAM"] = "LiberCode";
        psi.Environment["PROMPT_EOL_MARK"] = "";
        psi.Environment["COLUMNS"] = cols.ToString();
        psi.Environment["LINES"] = rows.ToString();
    }

    public void Resize(int cols, int rows)
    {
        if (!TerminalGeometry.TryCreate(rows, cols, out _)) return;
        Buffer.Resize(cols, rows);
        _native?.Resize(cols, rows);
    }

    public async Task WriteBytesAsync(byte[] data, CancellationToken ct = default)
    {
        if (data.Length == 0 || Volatile.Read(ref _disposed) != 0) return;
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (_native is not null)
            {
                await _native.WriteAsync(data, ct).ConfigureAwait(false);
                return;
            }
            if (_process is null || _process.HasExited) return;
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

    /// <summary>Writes only bounded cursor arrows to the same live Linux alternate-screen mode.</summary>
    public async Task TryWriteAlternateWheelAsync(TerminalAlternateWheelMode mode, int rows, CancellationToken attachment)
    {
        if (!CanWrite() || attachment.IsCancellationRequested) return;
        var entered = false;
        try
        {
            await _writeGate.WaitAsync(attachment).ConfigureAwait(false);
            entered = true;
            if (!CanWrite() || attachment.IsCancellationRequested || _native is not MacPtyTransport local ||
                Buffer.CaptureAlternateWheelMode() != mode) return;
            await local.WriteAlternateWheelAsync(Buffer, mode, rows, attachment).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or
            InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        finally { if (entered) _writeGate.Release(); }

        bool CanWrite() => OperatingSystem.IsLinux() && Volatile.Read(ref _disposed) == 0 &&
            !Completion.IsCompleted && Kind == InteractiveTerminalKind.LinuxNativePty;
    }

    /// <summary>Writes only bounded SGR cell wheel presses to the same live Linux mouse mode.</summary>
    public async Task TryWriteTrackedWheelAsync(TerminalTrackedWheelMode mode, int row, int column, int rows,
        CancellationToken attachment)
    {
        if (!CanWrite() || attachment.IsCancellationRequested) return;
        var entered = false;
        try
        {
            await _writeGate.WaitAsync(attachment).ConfigureAwait(false);
            entered = true;
            if (!CanWrite() || attachment.IsCancellationRequested || _native is not MacPtyTransport local ||
                Buffer.CaptureTrackedWheelMode() != mode) return;
            await local.WriteTrackedWheelAsync(Buffer, mode, row, column, rows, attachment).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or
            InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        finally { if (entered) _writeGate.Release(); }

        bool CanWrite() => OperatingSystem.IsLinux() && Volatile.Read(ref _disposed) == 0 &&
            !Completion.IsCompleted && Kind == InteractiveTerminalKind.LinuxNativePty;
    }

    /// <summary>Writes an already formatted application mouse report only to this live local native PTY.</summary>
    public async Task TryWriteMouseReportAsync(byte[] bytes, long expectedRevision, CancellationToken attachment,
        TerminalMousePixelGeometry? pixels = null)
    {
        if (bytes.Length is < 6 or > 32 || !CanWriteMouseReport() || attachment.IsCancellationRequested) return;
        var entered = false;
        try
        {
            await _writeGate.WaitAsync(attachment).ConfigureAwait(false);
            entered = true;
            if (!CanWriteMouseReport() || attachment.IsCancellationRequested || _native is not { } local ||
                (pixels is not null && Kind != InteractiveTerminalKind.LinuxNativePty) ||
                !Buffer.OwnsMousePacket(bytes, expectedRevision, pixels)) return;
            await local.WriteAsync(bytes, attachment).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or
            InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
        finally
        {
            if (entered) _writeGate.Release();
        }

        bool CanWriteMouseReport() => Volatile.Read(ref _disposed) == 0 && !Completion.IsCompleted &&
            Kind is InteractiveTerminalKind.LinuxNativePty or InteractiveTerminalKind.MacPty or
                InteractiveTerminalKind.WindowsConPty;
    }

    /// <summary>Admits input to its own terminal. A long startup write may finish later than admission.</summary>
    public Task<TerminalUserInputResult>? SubmitStartupInputAsync(byte[] bytes, out bool mayDefer,
        CancellationToken attachment = default)
    {
        mayDefer = _startupInput is not null && NativeStartupInputGate.IsOverlongLine(bytes);
        return _startupInput?.SubmitAsync(bytes, mayDefer, mayDefer ? attachment : default);
    }

    public Task InterruptAsync(CancellationToken attachment)
    {
        if (attachment.IsCancellationRequested) return Task.CompletedTask;
        _startupInput?.DiscardPending();
        return WriteBytesAsync([3], attachment);
    }

    public Task WriteUserControlAsync(byte[] bytes)
    {
        if (bytes is [4]) _startupInput?.DiscardPending();
        return WriteBytesAsync(bytes);
    }

    private async ValueTask<TerminalUserInputResult> WriteStartupInputAsync(
        byte[] data, Func<bool>? isCurrent, CancellationToken lifetime)
    {
        var acquired = false;
        var entered = false;
        try
        {
            await _writeGate.WaitAsync(lifetime).ConfigureAwait(false);
            acquired = true;
            if (Volatile.Read(ref _disposed) != 0 || lifetime.IsCancellationRequested ||
                _native is not { } native || (isCurrent is not null && !isCurrent()))
                return TerminalUserInputResult.ClosedBeforeWrite;
            entered = true;
            await native.WriteAsync(data, lifetime).ConfigureAwait(false);
            return TerminalUserInputResult.Written;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
        {
            return entered ? TerminalUserInputResult.DeliveryUncertain : TerminalUserInputResult.ClosedBeforeWrite;
        }
        finally { if (acquired) _writeGate.Release(); }
    }

    private static readonly byte[] BracketedPasteStart = "\u001b[200~"u8.ToArray();
    private static readonly byte[] BracketedPasteEnd = "\u001b[201~"u8.ToArray();
    private const int PasteChunkBytes = 64 * 1024;

    public Task WriteBracketedPasteAsync(string text, CancellationToken attachment) =>
        TryWritePasteWithResultAsync(text, bracketed: true, attachment);

    // True means this paste belongs to the bounded writer, including when
    // its attachment was revoked mid-write. Never retry those bytes.
    public async Task<bool> TryWriteLargePlainPasteAsync(string text, CancellationToken attachment) =>
        await TryWritePasteWithResultAsync(text, bracketed: false, attachment).ConfigureAwait(false) is not null;

    // Only null permits the ordinary input route, before any frame was attempted.
    public async Task<TerminalUserInputResult?> TryWritePasteWithResultAsync(string text, bool bracketed,
        CancellationToken attachment)
    {
        if (string.IsNullOrEmpty(text) || attachment.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            return bracketed ? TerminalUserInputResult.ClosedBeforeWrite : null;
        if (!bracketed)
        {
            if (text.Length <= PasteChunkBytes / 3 || _native is null || Encoding.UTF8.GetByteCount(text) <= PasteChunkBytes)
                return null;
            if (_startupInput is not null &&
                !await _startupInput.CanStartOwnedChunkPasteAsync(attachment).ConfigureAwait(false)) return null;
        }
        else if (_startupInput is not null &&
            !await _startupInput.WaitForOwnedChunkPasteAsync(attachment).ConfigureAwait(false))
        {
            // A startup write still owns priority. Do not emit even the opener,
            // nor defer a clipboard paste the caller must explicitly retry.
            return attachment.IsCancellationRequested || Volatile.Read(ref _disposed) != 0 || _cts.IsCancellationRequested
                ? TerminalUserInputResult.ClosedBeforeWrite : TerminalUserInputResult.RejectedBeforeWrite;
        }
        if (attachment.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
            return TerminalUserInputResult.ClosedBeforeWrite;
        return await WriteOwnedPasteAsync(Encoding.UTF8.GetBytes(text), bracketed, attachment).ConfigureAwait(false);
    }

    private async Task<TerminalUserInputResult> WriteOwnedPasteAsync(byte[] bytes, bool bracketed, CancellationToken attachment)
    {
        var acquired = false;
        var opened = false;
        var closed = false;
        var offset = 0;
        try
        {
            var lifetime = _cts.Token;
            await _writeGate.WaitAsync(attachment).ConfigureAwait(false);
            acquired = true;
            if (attachment.IsCancellationRequested || !CanWritePasteFrame(lifetime)) return TerminalUserInputResult.ClosedBeforeWrite;
            if (bracketed)
            {
                opened = await WritePasteFrameAsync(BracketedPasteStart, lifetime).ConfigureAwait(false);
                if (!opened) return TerminalUserInputResult.ClosedBeforeWrite;
            }
            while (offset < bytes.Length)
            {
                if (attachment.IsCancellationRequested || !CanWritePasteFrame(lifetime)) break;
                var end = offset + Math.Min(PasteChunkBytes, bytes.Length - offset);
                // Keep an entire UTF-8 scalar on one side of a cancellation boundary.
                while (end < bytes.Length && (bytes[end] & 0xc0) == 0x80) --end;
                if (!await WritePasteFrameAsync(bytes.AsMemory(offset, end - offset), lifetime).ConfigureAwait(false)) break;
                offset = end;
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
        finally
        {
            if (acquired)
            {
                try
                {
                    // Balance only the same endpoint that saw the opener, before another key can enter.
                    if (opened && Volatile.Read(ref _disposed) == 0)
                        closed = await WritePasteFrameAsync(BracketedPasteEnd, _cts.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
                finally { _writeGate.Release(); }
            }
        }
        // A frame prefix is not a payload. Count only fully accepted chunks,
        // never infer delivery from a write attempt or replay a rejected tail.
        // An acknowledged opener can leave the terminal in paste mode even
        // when the attachment is canceled before the first payload byte.
        if (offset == 0)
            return opened && !closed ? TerminalUserInputResult.DeliveryUncertain : TerminalUserInputResult.ClosedBeforeWrite;
        return offset == bytes.Length && (!bracketed || closed)
            ? TerminalUserInputResult.Written : TerminalUserInputResult.DeliveryUncertain;
    }

    private bool CanWritePasteFrame(CancellationToken lifetime) =>
        Volatile.Read(ref _disposed) == 0 && !lifetime.IsCancellationRequested;

    private async ValueTask<bool> WritePasteFrameAsync(ReadOnlyMemory<byte> data, CancellationToken lifetime)
    {
        if (!CanWritePasteFrame(lifetime)) return false;
        if (_native is not null)
        {
            await _native.WriteAsync(data, lifetime).ConfigureAwait(false);
            return true;
        }
        if (_process is null || _process.HasExited) return false;
        var stream = _process.StandardInput.BaseStream;
        await stream.WriteAsync(data, lifetime).ConfigureAwait(false);
        await stream.FlushAsync(lifetime).ConfigureAwait(false);
        return true;
    }

    public Task WriteTextAsync(string text, CancellationToken ct = default) =>
        string.IsNullOrEmpty(text) ? Task.CompletedTask : WriteBytesAsync(Encoding.UTF8.GetBytes(text), ct);

    public Task WriteCommandAsync(string command, CancellationToken ct = default) =>
        WriteTextAsync(command + "\r", ct);

    private void OnBufferResponseRequested(byte[] response)
    {
        _ = Task.Run(() => WriteBytesAsync(response));
    }

    private long _outputMark;

    public async Task WatchForegroundCommandAsync(Action<string?> changed, CancellationToken token)
    {
        if (Kind != InteractiveTerminalKind.LinuxNativePty || _native is not MacPtyTransport local ||
            local.RunningBrokerPid is not { } broker || Completion.IsCompleted) return;
        int? shell;
        try { shell = await local.BrokerShellPid.WaitAsync(TimeSpan.FromSeconds(2), token).ConfigureAwait(false); }
        catch (TimeoutException) { return; }
        if (shell is not { } pid || local.RunningBrokerPid != broker || Completion.IsCompleted) return;

        var monitor = new LinuxForegroundCommand(broker, pid);
        using var ticks = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (!Completion.IsCompleted && await ticks.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
            if (Completion.IsCompleted || local.RunningBrokerPid != broker) break;
            monitor.Tick(Interlocked.Read(ref _outputMark), () => monitor.Observe(token), name =>
            {
                if (!token.IsCancellationRequested && !Completion.IsCompleted && local.RunningBrokerPid == broker)
                    changed(name);
            });
        }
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
                if (Kind == InteractiveTerminalKind.LinuxNativePty) Interlocked.Increment(ref _outputMark);
                Buffer.Feed(buffer.AsSpan(0, read));
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task<int?> ObserveNativeExitAsync(ITerminalPtyTransport native, CancellationToken ct)
    {
        var pump = PumpRawStreamAsync(native.Output, ct);
        try
        {
            var exit = await native.Completion.WaitAsync(ct).ConfigureAwait(false);
            try { await pump.WaitAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false); }
            catch (TimeoutException) { _cts.Cancel(); }
            return Volatile.Read(ref _disposed) == 0 ? exit : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        finally
        {
            if (_startupInput is not null && Volatile.Read(ref _disposed) == 0)
            {
                try { _cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
            native.Dispose();
        }
    }

    private async Task<int?> ObserveExitAsync(Process process, Task stdoutPump, Task stderrPump, CancellationToken ct)
    {
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var exitCode = process.ExitCode;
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
        _native?.Dispose();
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch { }
        _process?.Dispose();
        _cts.Dispose();
    }
}
