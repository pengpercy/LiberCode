using System.Runtime.InteropServices;

namespace LiberCode.Core.Processes;

/// <summary>One successful Zed discovery per chooser owner. Never authorizes a launch.</summary>
public sealed class LinuxZedDiscovery(Func<string, CancellationToken, Task<bool>> versionProbe, TimeProvider? clock = null)
{
    private readonly TimeProvider _time = clock ?? TimeProvider.System;
    private readonly object _sync = new();
    private Entry? _last;
    private int _scan;

    private sealed record Entry(string? Home, string? Path, string File, Identity Stamp, long Confirmed);

    public void Invalidate()
    {
        lock (_sync)
        {
            ++_scan;
            _last = null;
        }
    }

    public async Task<string?> FindAsync(string? home, string? path, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux() || token.IsCancellationRequested) return null;
        Entry? prior;
        int visit;
        lock (_sync)
        {
            visit = ++_scan;
            prior = _last;
            _last = null;
        }
        // Walk the original order even on a hit. Missing or rejected binaries
        // are never remembered: an earlier installation must win immediately.
        IEnumerable<string> candidates = (path ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);
        if (home is not null && Path.IsPathFullyQualified(home))
            candidates = candidates.Prepend(Path.Combine(home, ".local", "bin"));
        foreach (var bin in candidates.Where(Path.IsPathFullyQualified).Distinct(StringComparer.Ordinal).Take(32))
        {
            foreach (var name in new[] { "zed", "zeditor" })
            {
                if (token.IsCancellationRequested) return null;
                var file = Path.Combine(bin, name);
                if (!File.Exists(file)) continue;
                var stamp = Observe(file);
                Entry? result = null;
                if (prior is not null && prior.File == file && prior.Home == home && prior.Path == path &&
                    prior.Stamp == stamp && _time.GetElapsedTime(prior.Confirmed) < TimeSpan.FromMinutes(1))
                    result = prior; // Never slide the expiration on a hit.
                else
                {
                    if (!await versionProbe(file, token).ConfigureAwait(false)) continue;
                    if (stamp is { } before)
                    {
                        if (Observe(file) != before) return null;
                        result = new(home, path, file, before, _time.GetTimestamp());
                    }
                }
                lock (_sync)
                {
                    if (visit != _scan || token.IsCancellationRequested) return null;
                    _last = result;
                }
                return file;
            }
        }
        return null;
    }

    // On older kernels/libcs and for symlinks retain the uncached version probe.
    // Linux statx has a fixed ABI, unlike struct stat. Never use path/mtime alone.
    private readonly record struct Identity(ulong Device, ulong Inode, ushort Mode, ulong Size,
        long Changed, uint ChangedNanos, long Modified, uint ModifiedNanos);

    private static Identity? Observe(string file)
    {
        const uint required = 0x3c3; // TYPE | MODE | MTIME | CTIME | INO | SIZE
        const int atFdcwd = -100, noFollow = 0x100;
        try
        {
            if (Statx(atFdcwd, file, noFollow, required, out var s) != 0 || (s.Mask & required) != required ||
                (s.Mode & 0xf000) != 0x8000 || (s.Mode & 0x49) == 0 || s.Inode == 0) return null;
            return new(s.Device, s.Inode, s.Mode, s.Size, s.Changed, s.ChangedNanos, s.Modified, s.ModifiedNanos);
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException) { return null; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(96)] public long Changed;
        [FieldOffset(104)] public uint ChangedNanos;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(120)] public uint ModifiedNanos;
        [FieldOffset(136)] public ulong Device; // major and minor
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string file,
        int flags, uint mask, out StatxBuffer result);
}
