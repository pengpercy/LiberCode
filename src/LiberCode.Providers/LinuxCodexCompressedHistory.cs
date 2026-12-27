using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using LiberCode.Contracts;

namespace LiberCode.Providers;

// Optional, deliberately narrow local Codex .jsonl.zst reader. This is not
// a generic archive or arbitrary path reader. Every new data read is under
// the explicitly configured sessions root, using only canonical rollout
// names and pinned regular single-link files. No provider process is used.
internal static class LinuxCodexCompressedHistory
{
    private const int MaxFrame = 16 * 1024 * 1024;
    private const int ScanBytes = 32 * 1024 * 1024;
    private const int MaxScanFiles = 64;
    private const int MaxEntries = 10000;
    private const int AtFdcwd = -100, AtEmptyPath = 0x1000;
    private const int OpenPath = 0x200000, DirectoryOnly = 0x10000, CloseOnExec = 0x80000, NonBlock = 0x800, NoFollow = 0x20000;
    private const ulong NoXdev = 0x01, NoMagicLinks = 0x02, NoSymlinks = 0x04, Beneath = 0x08;
    private const uint Required = 0x13c7; // mount, size, inode, ctime, mtime, nlink, mode, type
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal sealed record Snapshot(string Relative, string Id, string Text, DateTimeOffset? ModifiedAt);

    internal static bool CanUse(ProviderInstanceInfo provider, string root)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            provider.Driver != ProviderDriverKind.Codex ||
            provider.Configuration is not { HomePath: { Length: > 1 } home } config ||
            !string.IsNullOrEmpty(config.RemoteHost) || !home.StartsWith('/') || home.StartsWith("//", StringComparison.Ordinal) ||
            home.Length > 4000 || root.Length > 4095 || home.Any(c => char.IsControl(c) || c == '\uFFFD' || c == '\\'))
            return false;
        try
        {
            // No default-home fallback, tilde, dot, dotdot, or alternate
            // normalized spelling in this new compressed-only route.
            return Path.TrimEndingDirectorySeparator(home) == Path.GetFullPath(Path.TrimEndingDirectorySeparator(home)) &&
                Path.Combine(Path.TrimEndingDirectorySeparator(home), "sessions") == root &&
                StrictUtf8.GetByteCount(root) <= 4095 && root[1..].Split('/').All(component => component is { Length: > 0 } &&
                    component is not ("." or "..") && StrictUtf8.GetByteCount(component) <= 255);
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    internal static bool TryRolloutId(string relative, out string id)
    {
        id = "";
        // Local date buckets and a literal canonical Codex UUID basename.
        // Other historical naming formats remain unsupported, never broadened
        // to an arbitrary compressed file from the candidate object.
        var parts = relative.Split('/');
        if (parts.Length != 4 || parts[0].Length != 4 || parts[1].Length != 2 || parts[2].Length != 2 ||
            parts.Take(3).Any(part => !part.All(char.IsAsciiDigit))) return false;
        var name = parts[3];
        const string prefix = "rollout-";
        const string suffix = ".jsonl.zst";
        if (name.Length != prefix.Length + 19 + 1 + 36 + suffix.Length ||
            !name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(suffix, StringComparison.Ordinal) ||
            name[prefix.Length + 19] != '-' ||
            !DateTime.TryParseExact(name.AsSpan(prefix.Length, 19), "yyyy-MM-dd'T'HH-mm-ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            date.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) != string.Join('/', parts.Take(3))) return false;
        var session = name.Substring(prefix.Length + 20, 36);
        if (!Guid.TryParseExact(session, "D", out var guid) || guid == Guid.Empty || guid.ToString("D") != session)
            return false;
        id = session;
        return true;
    }

    internal static IReadOnlyList<Snapshot> Scan(string root, int limit, IReadOnlySet<string> plainIds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (limit <= 0 || !Available()) return [];
        try
        {
            using var owner = RootLease.Open(root);
            if (owner is null) return [];
            var result = new List<Snapshot>();
            var budget = new Budget(ScanBytes);
            int entries = 0, attempted = 0;
            foreach (var year in Names(owner.Root, 4, ref entries, token))
            {
                using var yearDir = OpenChildDirectory(owner.Root, year);
                if (yearDir.IsInvalid) continue;
                foreach (var month in Names(yearDir, 2, ref entries, token))
                {
                    using var monthDir = OpenChildDirectory(yearDir, month);
                    if (monthDir.IsInvalid) continue;
                    foreach (var day in Names(monthDir, 2, ref entries, token))
                    {
                        using var dayDir = OpenChildDirectory(monthDir, day);
                        if (dayDir.IsInvalid) continue;
                        foreach (var file in Names(dayDir, 0, ref entries, token))
                        {
                            token.ThrowIfCancellationRequested();
                            var relative = year + "/" + month + "/" + day + "/" + file;
                            if (!TryRolloutId(relative, out var id) || plainIds.Contains(id)) continue;
                            if (++attempted > MaxScanFiles || result.Count >= limit || budget.InputLeft <= 0 || budget.OutputLeft <= 0)
                                return result;
                            if (Read(owner, relative, id, budget, token) is { } snapshot)
                                result.Add(snapshot);
                        }
                    }
                }
            }
            return result;
        }
        catch (Exception error) when (Unavailable(error)) { return []; }
    }

    internal static Snapshot? Read(string root, string relative, string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryRolloutId(relative, out var expected) || expected != id || !Available()) return null;
        try
        {
            using var owner = RootLease.Open(root);
            return owner is null ? null : Read(owner, relative, id, new Budget(MaxFrame), token);
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    private sealed class Budget(int bytes)
    {
        internal int InputLeft = bytes;
        internal int OutputLeft = bytes;
    }

    private static Snapshot? Read(RootLease owner, string relative, string id, Budget budget, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (!PlainCounterpartAbsent(owner.Root, relative)) return null;
            using var probe = OpenResolved(owner.Root, relative, OpenPath | CloseOnExec,
                Beneath | NoXdev | NoMagicLinks | NoSymlinks);
            if (Observe(probe, directory: false) is not { } before || before.Mount != owner.Identity.Mount ||
                before.Size is 0 or > MaxFrame || before.Size > (ulong)budget.InputLeft) return null;
            // Never open a named candidate for data: the verified regular
            // inode is reopened through our own verified proc descriptor.
            using var opened = OpenAtHandle(owner.ProcFd, Fd(probe).ToString(CultureInfo.InvariantCulture),
                NonBlock | CloseOnExec);
            if (Observe(opened, directory: false) != before) return null;
            budget.InputLeft -= (int)before.Size;
            var bytes = new byte[(int)before.Size];
            using var stream = new FileStream(opened, FileAccess.Read);
            for (var offset = 0; offset < bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                var count = stream.Read(bytes, offset, Math.Min(64 * 1024, bytes.Length - offset));
                if (count == 0) return null;
                offset += count;
            }
            token.ThrowIfCancellationRequested();
            if (stream.ReadByte() != -1 || !StillCurrent(owner, opened, relative, before)) return null;
            // Decode only the snapshot whose pinned and currently named
            // identities still agree, with no plain counterpart. Recheck the
            // same authority boundary after potentially lengthy decompression.
            if (Decode(bytes, budget, token) is not { } text) return null;
            token.ThrowIfCancellationRequested();
            if (!StillCurrent(owner, opened, relative, before)) return null;
            token.ThrowIfCancellationRequested();
            return new(relative, id, text, Timestamp(before));
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    private static bool StillCurrent(RootLease owner, SafeFileHandle opened, string relative, Node before)
    {
        if (Observe(opened, directory: false) != before) return false;
        using var currentRoot = OpenRoot(owner.Path);
        if (Observe(currentRoot, directory: true) is not { } rootNow || !SameDirectory(owner.Identity, rootNow))
            return false;
        using var current = OpenResolved(currentRoot, relative, OpenPath | CloseOnExec,
            Beneath | NoXdev | NoMagicLinks | NoSymlinks);
        return Observe(current, directory: false) == before && PlainCounterpartAbsent(currentRoot, relative);
    }

    private static string? Decode(byte[] bytes, Budget budget, CancellationToken token)
    {
        // Reject skippable and dictionary frames, unknown decompressed sizes,
        // trailing/concatenated frames, and oversized windows before allocating
        // or asking the native decoder to decompress.
        if (bytes.Length < 6 || bytes[0] != 0x28 || bytes[1] != 0xb5 || bytes[2] != 0x2f || bytes[3] != 0xfd ||
            (bytes[4] & 0x0b) != 0) return null;
        var single = (bytes[4] & 0x20) != 0;
        if (!single)
        {
            var descriptor = bytes[5];
            var log = 10 + (descriptor >> 3);
            if (log > 24) return null;
            var basis = 1L << log;
            if (basis + (basis >> 3) * (descriptor & 7) > MaxFrame) return null;
        }
        var size = FrameContentSize(bytes, (nuint)bytes.Length);
        if (size is 0 or > MaxFrame || size > (ulong)budget.OutputLeft) return null;
        var encoded = FrameCompressedSize(bytes, (nuint)bytes.Length);
        if (IsError(encoded) != 0 || encoded != (nuint)bytes.Length) return null;
        budget.OutputLeft -= (int)size;
        var output = new byte[(int)size];
        token.ThrowIfCancellationRequested();
        var actual = Decompress(output, (nuint)output.Length, bytes, (nuint)bytes.Length);
        token.ThrowIfCancellationRequested();
        return IsError(actual) == 0 && actual == (nuint)output.Length
            ? StrictUtf8.GetString(output) : null;
    }

    // An exact corresponding plain rollout, even one not parsed during the
    // scan or appearing while this selection was pending, wins over this
    // compressed-only route. Confirm absence with metadata only; permissions,
    // alias leaves and other errors do not count as absence.
    private static bool PlainCounterpartAbsent(SafeFileHandle root, string relative)
    {
        var descriptor = OpenAt2(437, Fd(root), relative[..^4],
            new OpenHow { Flags = OpenPath | NoFollow | CloseOnExec, Mode = 0,
                Resolve = Beneath | NoXdev | NoMagicLinks | NoSymlinks }, (nuint)24);
        var error = Marshal.GetLastPInvokeError();
        using var probe = new SafeFileHandle(new IntPtr(descriptor), ownsHandle: true);
        return probe.IsInvalid && error == 2; // ENOENT
    }

    private static bool Available()
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !NativeLibrary.TryLoad("libzstd.so.1", out var library)) return false;
        try
        {
            return NativeLibrary.TryGetExport(library, "ZSTD_getFrameContentSize", out _) &&
                NativeLibrary.TryGetExport(library, "ZSTD_findFrameCompressedSize", out _) &&
                NativeLibrary.TryGetExport(library, "ZSTD_decompress", out _) &&
                NativeLibrary.TryGetExport(library, "ZSTD_isError", out _);
        }
        finally { NativeLibrary.Free(library); }
    }

    // Read one already pinned directory via its own descriptor, with no
    // fresh absolute /proc path or recursive pathname enumeration. The
    // x86-64 Linux dirent ABI is [ino64, off64, reclen16, type8, name...].
    // Validate each record's reported size and NUL terminator before reading.
    private static string[] Names(SafeFileHandle dir, int digits, ref int entries, CancellationToken token)
    {
        if (entries >= MaxEntries || Observe(dir, directory: true) is not { } identity) return [];
        token.ThrowIfCancellationRequested();
        using var descriptor = OpenAtHandle(dir, ".", DirectoryOnly | NoFollow | NonBlock | CloseOnExec);
        if (Observe(descriptor, directory: true) is not { } opened || !SameDirectory(identity, opened)) return [];
        var names = new List<string>();
        var bytes = new byte[255];
        bool valid = true;
        var stream = FdOpenDirectory(Fd(descriptor));
        if (stream == IntPtr.Zero) return [];
        // POSIX fdopendir takes sole ownership only on success.
        descriptor.SetHandleAsInvalid();
        try
        {
            while (entries < MaxEntries)
            {
                token.ThrowIfCancellationRequested();
                var record = ReadDirectory(stream);
                if (record == IntPtr.Zero)
                {
                    valid = Marshal.GetLastPInvokeError() == 0;
                    break;
                }
                ++entries;
                const int nameOffset = 19;
                var recordLength = unchecked((ushort)Marshal.ReadInt16(record, 16));
                if (recordLength is < nameOffset + 1 or > 280) { valid = false; break; }
                var length = 0;
                bool terminated = false;
                for (var offset = nameOffset; offset < recordLength; offset++)
                {
                    var value = Marshal.ReadByte(record, offset);
                    if (value == 0) { terminated = true; break; }
                    if (length == bytes.Length) break;
                    bytes[length++] = value;
                }
                if (!terminated || length == 0) { valid = false; break; }
                string name;
                try { name = StrictUtf8.GetString(bytes, 0, length); }
                catch (DecoderFallbackException) { continue; }
                if (digits == 0 ? name.EndsWith(".jsonl.zst", StringComparison.Ordinal) :
                        name.Length == digits && name.All(char.IsAsciiDigit))
                    names.Add(name);
            }
        }
        finally { if (CloseDirectory(stream) != 0) valid = false; }
        return valid ? names.OrderDescending(StringComparer.Ordinal).ToArray() : [];
    }

    private sealed class RootLease(string path, SafeFileHandle root, Node identity, SafeFileHandle procFd) : IDisposable
    {
        internal string Path { get; } = path;
        internal SafeFileHandle Root { get; } = root;
        internal Node Identity { get; } = identity;
        internal SafeFileHandle ProcFd { get; } = procFd;
        internal static RootLease? Open(string path)
        {
            SafeFileHandle? root = null, procFd = null;
            try
            {
                root = OpenRoot(path);
                if (Observe(root, directory: true) is not { } identity || !LocalFilesystem(root)) return null;
                using var proc = OpenAbsolute("/proc");
                if (!ProcFilesystem(proc)) return null;
                using var self = OpenAtHandle(proc, "self", OpenPath | DirectoryOnly | CloseOnExec);
                if (!ProcFilesystem(self)) return null;
                procFd = OpenResolved(self, "fd", OpenPath | DirectoryOnly | CloseOnExec,
                    Beneath | NoXdev | NoMagicLinks | NoSymlinks);
                if (!ProcFilesystem(procFd)) return null;
                var lease = new RootLease(path, root, identity, procFd);
                root = procFd = null;
                return lease;
            }
            finally { root?.Dispose(); procFd?.Dispose(); }
        }
        public void Dispose() { ProcFd.Dispose(); Root.Dispose(); }
    }

    private static SafeFileHandle OpenRoot(string root) => OpenAbsolute(root);
    private static SafeFileHandle OpenAbsolute(string path) =>
        new(new IntPtr(OpenAt2(437, AtFdcwd, path,
            new OpenHow { Flags = OpenPath | DirectoryOnly | CloseOnExec, Mode = 0, Resolve = NoMagicLinks | NoSymlinks },
            (nuint)24)), ownsHandle: true);
    private static SafeFileHandle OpenChildDirectory(SafeFileHandle parent, string name) => OpenResolved(parent, name,
        OpenPath | DirectoryOnly | CloseOnExec, Beneath | NoXdev | NoMagicLinks | NoSymlinks);
    private static SafeFileHandle OpenResolved(SafeFileHandle parent, string name, int flags, ulong resolve) =>
        new(new IntPtr(OpenAt2(437, Fd(parent), name,
            new OpenHow { Flags = (ulong)flags, Mode = 0, Resolve = resolve }, (nuint)24)), ownsHandle: true);
    private static SafeFileHandle OpenAtHandle(SafeFileHandle parent, string name, int flags) =>
        new(new IntPtr(OpenAt(Fd(parent), name, flags)), ownsHandle: true);
    private static int Fd(SafeFileHandle file) => file.DangerousGetHandle().ToInt32();
    private static bool LocalFilesystem(SafeFileHandle directory) =>
        !directory.IsInvalid && Fstatfs(Fd(directory), out var info) == 0 && info.Type is
            0xef53 or 0x58465342 or 0x9123683e or 0x794c7630 or 0x01021994;
    private static bool ProcFilesystem(SafeFileHandle directory) =>
        !directory.IsInvalid && Fstatfs(Fd(directory), out var info) == 0 && info.Type == 0x9fa0;

    private readonly record struct Node(ulong Mount, ulong Device, ulong Inode, ushort Mode, uint Links,
        ulong Size, long Changed, uint ChangedNanos, long Modified, uint ModifiedNanos);
    private static Node? Observe(SafeFileHandle handle, bool directory)
    {
        if (handle.IsInvalid || Statx(Fd(handle), "", AtEmptyPath, Required, out var s) != 0 ||
            (s.Mask & Required) != Required || s.Mount == 0 || s.Inode == 0 ||
            (s.Mode & 0xf000) != (directory ? 0x4000 : 0x8000) || !directory && s.Links != 1)
            return null;
        return new(s.Mount, s.Device, s.Inode, s.Mode, s.Links, s.Size,
            s.Changed, s.ChangedNanos, s.Modified, s.ModifiedNanos);
    }
    private static bool SameDirectory(Node left, Node right) => left.Mount == right.Mount &&
        left.Device == right.Device && left.Inode == right.Inode && left.Mode == right.Mode;
    private static DateTimeOffset? Timestamp(Node node)
    {
        try { return DateTimeOffset.FromUnixTimeSeconds(node.Modified).AddTicks(node.ModifiedNanos / 100); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
    private static bool Unavailable(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenHow { public ulong Flags, Mode, Resolve; }
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(96)] public long Changed;
        [FieldOffset(104)] public uint ChangedNanos;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(120)] public uint ModifiedNanos;
        [FieldOffset(136)] public ulong Device;
        [FieldOffset(144)] public ulong Mount;
    }
    [StructLayout(LayoutKind.Explicit, Size = 120)]
    private struct StatfsBuffer { [FieldOffset(0)] public long Type; }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern long OpenAt2(long number, int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        in OpenHow how, nuint size);
    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenAt(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
    [DllImport("libc", EntryPoint = "fdopendir")]
    private static extern IntPtr FdOpenDirectory(int fd);
    [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static extern IntPtr ReadDirectory(IntPtr directory);
    [DllImport("libc", EntryPoint = "closedir")]
    private static extern int CloseDirectory(IntPtr directory);
    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(int fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out StatxBuffer stat);
    [DllImport("libc", EntryPoint = "fstatfs")]
    private static extern int Fstatfs(int fd, out StatfsBuffer stat);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_getFrameContentSize")]
    private static extern ulong FrameContentSize(byte[] source, nuint size);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_findFrameCompressedSize")]
    private static extern nuint FrameCompressedSize(byte[] source, nuint size);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_decompress")]
    private static extern nuint Decompress([Out] byte[] output, nuint capacity, byte[] source, nuint size);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_isError")]
    private static extern uint IsError(nuint result);
}
