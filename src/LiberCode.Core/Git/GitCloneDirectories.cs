using System.Runtime.InteropServices;

namespace LiberCode.Core.Git;

internal static class GitCloneDirectories
{
    // Never follow an existing staging name, even if it appeared after a UI path check.
    internal static bool TryCreateStage(string path)
    {
        const uint ownerOnly = 0x1c0; // 0700
        try
        {
            if (OperatingSystem.IsWindows()) return CreateDirectory(path, IntPtr.Zero);
            if (OperatingSystem.IsMacOS()) return MkdirMac(path, (ushort)ownerOnly) == 0;
            if (OperatingSystem.IsLinux()) return MkdirLinux(path, ownerOnly) == 0;
            return false;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    // Atomic no-replace: an empty folder or symlink created concurrently by
    // another process remains theirs. No fallback to ordinary POSIX rename.
    internal static bool TryPromoteNewCheckout(string source, string destination)
    {
        const int atCurrentWorkingDirectory = -100;
        const uint renameNoReplace = 1;
        const uint renameExclusive = 4;
        try
        {
            if (OperatingSystem.IsWindows()) return MoveFile(source, destination);
            if (OperatingSystem.IsMacOS()) return RenameMac(source, destination, renameExclusive) == 0;
            if (OperatingSystem.IsLinux())
                return RenameLinux(atCurrentWorkingDirectory, source, atCurrentWorkingDirectory,
                    destination, renameNoReplace) == 0;
            return false;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr security);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFile(string source, string destination);

    [DllImport("libc", EntryPoint = "mkdir")]
    private static extern int MkdirLinux([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libSystem.B.dylib", EntryPoint = "mkdir")]
    private static extern int MkdirMac([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ushort mode);

    [DllImport("libc", EntryPoint = "renameat2")]
    private static extern int RenameLinux(int sourceDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        int destinationDir, [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);

    [DllImport("libSystem.B.dylib", EntryPoint = "renamex_np")]
    private static extern int RenameMac([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string destination, uint flags);
}
