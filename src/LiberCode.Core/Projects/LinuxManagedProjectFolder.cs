using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LiberCode.Core.Projects;

/// <summary>Creation-only authority for one new folder in the application's private Linux namespace.</summary>
public sealed class LinuxManagedProjectFolder : IDisposable
{
    public const string RootDirectoryName = "managed-projects";
    private readonly string _database;
    private readonly string _slug;
    private readonly SafeFileHandle _parent, _databaseFile, _root, _child;
    private readonly Node _databaseNode, _parentNode, _rootNode, _childNode;

    private LinuxManagedProjectFolder(string database, string slug, SafeFileHandle parent,
        SafeFileHandle databaseFile, SafeFileHandle root, SafeFileHandle child,
        Node databaseNode, Node parentNode, Node rootNode, Node childNode)
    {
        _database = database;
        _slug = slug;
        _parent = parent;
        _databaseFile = databaseFile;
        _root = root;
        _child = child;
        _databaseNode = databaseNode;
        _parentNode = parentNode;
        _rootNode = rootNode;
        _childNode = childNode;
        Path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(database)!, RootDirectoryName, slug);
    }

    public string Path { get; }

    public static bool IsSupported => OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    public static LinuxManagedProjectFolder? TryCreate(string applicationDatabasePath, string slug) =>
        TryCreateForHome(applicationDatabasePath, slug, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static LinuxManagedProjectFolder? TryCreateForHome(string database, string slug, string home)
    {
        if (!IsSupported || !ValidSlug(slug) || !System.IO.Path.IsPathFullyQualified(home) ||
            !string.Equals(database, System.IO.Path.Combine(home, ".libercode", "libercode.db"), StringComparison.Ordinal))
            return null;

        try
        {
            var uid = GetEffectiveUid();
            using var parent = OpenDirectory(System.IO.Path.GetDirectoryName(database)!);
            if (!GetNode(parent, directory: true, uid, 0x12, out var parentNode) || !LocalFilesystem(parent)) return null;
            using var db = Open(Fd(parent), "libercode.db", OpenPath | NoFollow | CloseOnExec);
            if (!GetNode(db, directory: false, uid, 0x12, out var databaseNode) || databaseNode.Mount != parentNode.Mount) return null;

            // Existing private infrastructure may be reused, never the requested child.
            if (MkdirAt(Fd(parent), RootDirectoryName, PrivateMode) != 0 && Marshal.GetLastPInvokeError() != AlreadyExists)
                return null;
            using var root = Open(Fd(parent), RootDirectoryName, DirectoryFlags);
            if (!GetPrivateDirectory(root, uid, out var rootNode) || rootNode.Mount != parentNode.Mount || !LocalFilesystem(root))
                return null;
            if (MkdirAt(Fd(root), slug, PrivateMode) != 0) return null;

            var child = Open(Fd(root), slug, DirectoryFlags);
            if (!GetPrivateDirectory(child, uid, out var childNode) || childNode.Mount != rootNode.Mount)
            {
                child.Dispose();
                return null;
            }
            var heldParent = Duplicate(parent);
            var heldDatabase = Duplicate(db);
            var heldRoot = Duplicate(root);
            if (heldParent.IsInvalid || heldDatabase.IsInvalid || heldRoot.IsInvalid)
            {
                heldParent.Dispose();
                heldDatabase.Dispose();
                heldRoot.Dispose();
                child.Dispose();
                return null;
            }
            var receipt = new LinuxManagedProjectFolder(database, slug, heldParent, heldDatabase, heldRoot, child,
                databaseNode, parentNode, rootNode, childNode);
            if (receipt.StillCurrent()) return receipt;
            receipt.Dispose(); // Never remove by pathname, including when verification fails.
            return null;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    public bool StillCurrent()
    {
        // The receipt is used and disposed on the same owner thread.
        if (_child.IsClosed || _child.IsInvalid) return false;
        try
        {
            var uid = GetEffectiveUid();
            if (!GetPrivateDirectory(_child, uid, out var held) || held != _childNode ||
                !GetNode(_parent, directory: true, uid, 0x12, out var pinnedParent) || pinnedParent != _parentNode ||
                !GetNode(_databaseFile, directory: false, uid, 0x12, out var pinnedDatabase) || pinnedDatabase != _databaseNode ||
                !GetPrivateDirectory(_root, uid, out var pinnedRoot) || pinnedRoot != _rootNode)
                return false;
            using var parent = OpenDirectory(System.IO.Path.GetDirectoryName(_database)!);
            if (!GetNode(parent, directory: true, uid, 0x12, out var parentNode) || parentNode != _parentNode || !LocalFilesystem(parent))
                return false;
            using var db = Open(Fd(parent), "libercode.db", OpenPath | NoFollow | CloseOnExec);
            if (!GetNode(db, directory: false, uid, 0x12, out var databaseNode) || databaseNode != _databaseNode || databaseNode.Mount != parentNode.Mount)
                return false;
            using var root = Open(Fd(parent), RootDirectoryName, DirectoryFlags);
            if (!GetPrivateDirectory(root, uid, out var rootNode) || rootNode != _rootNode || !LocalFilesystem(root))
                return false;
            using var child = Open(Fd(root), _slug, DirectoryFlags);
            return GetPrivateDirectory(child, uid, out var childNode) && childNode == _childNode;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    public void Dispose()
    {
        _child.Dispose();
        _root.Dispose();
        _databaseFile.Dispose();
        _parent.Dispose();
    }

    private static bool ValidSlug(string slug) =>
        slug.Length is > 0 and <= 64 && char.IsAsciiLetterOrDigit(slug[0]) &&
        char.IsAsciiLetterOrDigit(slug[^1]) &&
        slug.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    private static SafeFileHandle OpenDirectory(string absolute)
    {
        if (!absolute.StartsWith('/') || absolute.StartsWith("//", StringComparison.Ordinal))
            return new(new IntPtr(-1), ownsHandle: true);
        var parts = absolute[1..].Split('/');
        if (parts.Length > 64 || parts.Any(s => s.Length == 0 || s is "." or ".." || s.Contains('\0')))
            return new(new IntPtr(-1), ownsHandle: true);
        var current = Open(-100, "/", DirectoryFlags);
        foreach (var part in parts)
        {
            if (current.IsInvalid) break;
            var next = Open(Fd(current), part, DirectoryFlags);
            current.Dispose();
            current = next;
        }
        return current;
    }

    private static SafeFileHandle Open(int directory, string path, int flags) =>
        new(new IntPtr(OpenAt(directory, path, flags)), ownsHandle: true);
    private static SafeFileHandle Duplicate(SafeFileHandle file) =>
        new(new IntPtr(Fcntl(Fd(file), 1030, 3)), ownsHandle: true); // F_DUPFD_CLOEXEC

    private static bool LocalFilesystem(SafeFileHandle file) =>
        !file.IsInvalid && Fstatfs(Fd(file), out var info) == 0 && info.Type is
            0xef53 or 0x58465342 or 0x9123683e or 0x794c7630 or 0x01021994;
        // linux/magic.h: ext2/3/4, XFS, Btrfs, overlayfs, tmpfs. Unknown mounts fail closed.

    private static int Fd(SafeFileHandle file) => file.DangerousGetHandle().ToInt32();

    private static bool GetPrivateDirectory(SafeFileHandle file, uint uid, out Node node) =>
        GetNode(file, directory: true, uid, 0, out node) && (node.Mode & 0x0fff) == PrivateMode;

    private static bool GetNode(SafeFileHandle file, bool directory, uint uid, uint forbidden, out Node node)
    {
        node = default;
        const uint required = 0x110b; // mount ID, inode, uid, mode, type
        if (file.IsInvalid || Statx(Fd(file), "", AtEmptyPath, required, out var s) != 0 ||
            (s.Mask & required) != required || s.Inode == 0 || s.Mount == 0 || s.Uid != uid ||
            (s.Mode & 0xf000) != (directory ? 0x4000 : 0x8000) || (s.Mode & forbidden) != 0)
            return false;
        node = new(s.Mount, s.Device, s.Inode, s.Mode);
        return true;
    }

    private readonly record struct Node(ulong Mount, ulong Device, ulong Inode, ushort Mode);

    private const int OpenPath = 0x200000, NoFollow = 0x20000, CloseOnExec = 0x80000;
    private const int DirectoryFlags = OpenPath | NoFollow | CloseOnExec | 0x10000;
    private const int AlreadyExists = 17, AtEmptyPath = 0x1000;
    private const uint PrivateMode = 0x1c0; // 0700

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public ulong Device;
        [FieldOffset(144)] public ulong Mount;
    }

    // x86-64 Linux native struct statfs: signed 64-bit f_type followed by
    // 14 machine words (including fsid_t's two 32-bit elements), 120 bytes.
    [StructLayout(LayoutKind.Explicit, Size = 120)]
    private struct StatfsBuffer
    {
        [FieldOffset(0)] public long Type;
    }

    [DllImport("libc", EntryPoint = "fstatfs")]
    private static extern int Fstatfs(int fd, out StatfsBuffer info);
    [DllImport("libc", EntryPoint = "fcntl")]
    private static extern int Fcntl(int fd, int command, int argument);
    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenAt(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAt(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out StatxBuffer result);
    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUid();
}
