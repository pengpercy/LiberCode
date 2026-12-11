using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using LiberCode.Core.Projects;

namespace LiberCode.Helpers;

/// <summary>Best-effort Linux foreground pulse beside the existing per-user desktop lock. No payload is read.</summary>
internal sealed class DesktopInstanceActivation : IDisposable
{
    private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode MarkerMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const string DirectoryName = "desktop-activation";
    private const string MarkerName = "show.pending";
    private const int TypeMask = 0xf000, DirectoryType = 0x4000, RegularType = 0x8000, ModeMask = 0x0fff;
    private enum Pulse { None, Rejected, Accepted }

    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource<Action> _windowReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _listener;
    private int _disposed;

    public DesktopInstanceActivation(string? appData, DateTime startedUtc)
    {
        var signal = SignalDirectory(appData, CancellationToken.None);
        _listener = signal is null ? Task.CompletedTask : ListenAsync(signal, startedUtc, _stopping.Token);
    }

    public void Attach(Action reveal) => _windowReady.TrySetResult(reveal);

    public static bool Request(string? appData = null)
    {
        if (!OperatingSystem.IsLinux()) return false;
        var signal = SignalDirectory(appData, CancellationToken.None);
        if (signal is null) return false;
        var marker = Path.Combine(signal, MarkerName);
        try
        {
            using var pulse = new FileStream(marker, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = MarkerMode
            });
            return true;
        }
        catch (IOException)
        {
            // Repeated launches can share a pending pulse. Never open an existing entry.
            return IsMarker(marker, CancellationToken.None);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or NotSupportedException
            or InvalidOperationException or System.Security.SecurityException) { return false; }
    }

    private async Task ListenAsync(string signal, DateTime startedUtc, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(180));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var pulse = Consume(signal, startedUtc, token);
                if (pulse == Pulse.Rejected)
                {
                    // A malformed entry may remain for this entire desktop visit.
                    // Do not fork metadata probes at the normal activation cadence.
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
                    continue;
                }
                if (pulse != Pulse.Accepted) continue;
                var reveal = await _windowReady.Task.WaitAsync(token).ConfigureAwait(false);
                // Pulses that arrived while the same window was still opening need only one reveal.
                var extra = Consume(signal, startedUtc, token);
                if (!token.IsCancellationRequested) reveal();
                if (extra == Pulse.Rejected)
                    await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (InvalidOperationException error)
        {
            AppDiagnostics.Event("single-instance.activation-unavailable", error);
        }
    }

    private static Pulse Consume(string signal, DateTime startedUtc, CancellationToken token)
    {
        var marker = Path.Combine(signal, MarkerName);
        try
        {
            if (!File.Exists(marker)) return Pulse.None;
            if (!MightBeMarker(marker) || !TrustedDirectoryChain(signal, requirePrivateLeaf: true, token) ||
                !HasOwnedRegularMarker(marker, token))
                return Pulse.Rejected;
            var now = DateTime.UtcNow;
            var timestamp = File.GetLastWriteTimeUtc(marker);
            File.Delete(marker); // unlink the named entry; never open or read it
            return timestamp >= startedUtc && timestamp <= now && now - timestamp < TimeSpan.FromSeconds(20)
                ? Pulse.Accepted : Pulse.None;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return Pulse.Rejected; }
    }

    private static bool MightBeMarker(string marker)
    {
        if (!OperatingSystem.IsLinux()) return false;
        var entry = new FileInfo(marker);
        return entry.Exists && entry.LinkTarget is null && entry.Length == 0 &&
            File.GetUnixFileMode(marker) == MarkerMode;
    }

    private static bool HasOwnedRegularMarker(string marker, CancellationToken token) =>
        ReadShapes([marker], token) is [{ Owner: var owner, Mode: var mode }] &&
        owner == GetEffectiveUserId() && (mode & TypeMask) == RegularType && (mode & ModeMask) == (int)MarkerMode;

    private static bool IsMarker(string marker, CancellationToken token)
    {
        try { return MightBeMarker(marker) && HasOwnedRegularMarker(marker, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    private static string? SignalDirectory(string? appData, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) return null;
        try
        {
            appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!Path.IsPathFullyQualified(appData)) return null;
            // Acquisition creates this existing scope. Activation never makes up a different profile.
            var instanceDirectory = Path.GetFullPath(Path.Combine(appData, "LiberCode"));
            if (!TrustedDirectoryChain(instanceDirectory, requirePrivateLeaf: false, token) ||
                !HasKnownPosixPermissions(instanceDirectory, token)) return null;
            var signal = Path.Combine(instanceDirectory, DirectoryName);
            if (new DirectoryInfo(signal).LinkTarget is not null) return null;
            if (!Directory.Exists(signal)) Directory.CreateDirectory(signal, DirectoryMode);
            return TrustedDirectoryChain(signal, requirePrivateLeaf: true, token) ? signal : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException
            or System.Security.SecurityException) { return null; }
    }

    private static bool HasKnownPosixPermissions(string directory, CancellationToken token) =>
        RunStat(["-f", "-c", "%T", "--", directory], token)?.TrimEnd('\r', '\n')
            is "ext2/ext3" or "btrfs" or "xfs" or "f2fs" or "tmpfs" or "ramfs" or "overlayfs";

    private static bool TrustedDirectoryChain(string path, bool requirePrivateLeaf, CancellationToken token)
    {
        var paths = new List<string>();
        for (DirectoryInfo? parent = new(path); parent is not null; parent = parent.Parent)
        {
            if (paths.Count == 32) return false;
            paths.Add(parent.FullName);
        }

        if (ReadShapes(paths, token) is not { } shapes) return false;
        var user = GetEffectiveUserId();
        for (var i = 0; i < shapes.Length; i++)
        {
            var (owner, mode) = shapes[i];
            if ((mode & TypeMask) != DirectoryType || (owner != 0 && owner != user))
                return false; // stat does not dereference the last component, so reject linked ancestors as well
            if ((mode & 0x12) != 0 && (mode & (int)UnixFileMode.StickyBit) == 0)
                return false; // no group/other writable parents except a trusted sticky directory (e.g. /tmp)
            if (i == 0 && (owner != user || (requirePrivateLeaf && (mode & ModeMask) != (int)DirectoryMode)))
                return false;
        }
        return true;
    }

    private static (uint Owner, int Mode)[]? ReadShapes(IReadOnlyList<string> paths, CancellationToken token)
    {
        var response = RunStat(["-c", "%u:%f", "--", ..paths], token);
        if (response is null) return null;
        var lines = response.TrimEnd('\r', '\n').Split('\n');
        if (lines.Length != paths.Count) return null;
        var shapes = new (uint Owner, int Mode)[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var fields = lines[i].Split(':');
            if (fields is not [var owner, var mode] ||
                !uint.TryParse(owner, NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ||
                !int.TryParse(mode, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
                return null;
            shapes[i] = (uid, bits);
        }
        return shapes;
    }

    private static string? RunStat(IReadOnlyList<string> arguments, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(350));
        var start = new ProcessStartInfo("/usr/bin/stat");
        start.Environment["LC_ALL"] = "C";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            // The secondary normally signals before Avalonia starts. Also keep
            // the synchronous metadata check safe if called on a dispatcher thread.
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, deadline.Token), deadline.Token)
                .GetAwaiter().GetResult();
            return result.ExitCode == 0 ? result.StdOut : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
            or OperationCanceledException or InvalidOperationException or NotSupportedException
            or System.Security.SecurityException) { return null; }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stopping.Cancel();
        try { _listener.GetAwaiter().GetResult(); }
        finally { _stopping.Dispose(); }
    }
}
