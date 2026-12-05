using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32.SafeHandles;

namespace LiberCode.Core.Automation;

public enum ScheduledWorkerRole { Foreground, Worker }

/// <summary>Exclusive roles scoped to the schedule database, never to a PID or timeout.</summary>
public static class ScheduledWorkerLease
{
    private const int LockExclusiveNonBlocking = 2 | 4; // LOCK_EX | LOCK_NB on Linux and macOS.

    [DllImport("libc", EntryPoint = "flock")]
    private static extern int LinuxFlock(SafeFileHandle file, int operation);

    [DllImport("libSystem.B.dylib", EntryPoint = "flock")]
    private static extern int MacFlock(SafeFileHandle file, int operation);

    /// <summary>
    /// Attempts to take a role without waiting. Null also means the role could not
    /// be acquired safely. Disposal or process exit closes the OS lock.
    /// </summary>
    public static IDisposable? TryAcquire(string databasePath, ScheduledWorkerRole role)
    {
        if (role is not (ScheduledWorkerRole.Foreground or ScheduledWorkerRole.Worker) ||
            string.IsNullOrWhiteSpace(databasePath))
            return null;
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            return null;

        try
        {
            var database = CanonicalDatabase(databasePath);
            var suffix = role == ScheduledWorkerRole.Foreground ? ".foreground.lock" : ".worker.lock";
            var lockPath = database + suffix;
            if (new FileInfo(lockPath).LinkTarget is not null) return null;
            var windows = OperatingSystem.IsWindows();
            // Native flock is per open handle, including two handles within the same
            // process, and remains enforced if .NET FileStream locking is disabled.
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                windows ? FileShare.None : FileShare.ReadWrite);
            try
            {
                if (windows || (OperatingSystem.IsMacOS()
                        ? MacFlock(stream.SafeFileHandle, LockExclusiveNonBlocking)
                        : LinuxFlock(stream.SafeFileHandle, LockExclusiveNonBlocking)) == 0)
                    return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
            stream.Dispose();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or SecurityException or DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Snapshot only; true also means availability could not be established.</summary>
    public static bool IsHeld(string databasePath, ScheduledWorkerRole role)
    {
        using var lease = TryAcquire(databasePath, role);
        return lease is null;
    }

    private static string CanonicalDatabase(string databasePath)
    {
        var full = Path.GetFullPath(databasePath);
        if (OperatingSystem.IsWindows() && full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("An operating-system lease requires a local database path.");
        return Resolve(new FileInfo(full), 0).FullName;
    }

    private static FileSystemInfo Resolve(FileSystemInfo path, int depth)
    {
        if (depth >= 256) throw new IOException("The schedule database path is too deeply nested.");
        if (path is DirectoryInfo { Parent: null }) return path;
        var parent = path switch
        {
            FileInfo file => file.Directory!,
            DirectoryInfo directory => directory.Parent!,
            _ => throw new NotSupportedException()
        };
        var canonicalParent = Resolve(parent, depth + 1);
        var joined = Path.Combine(canonicalParent.FullName, path.Name);
        FileSystemInfo member = path is DirectoryInfo ? new DirectoryInfo(joined) : new FileInfo(joined);
        if (member.LinkTarget is not null)
        {
            var target = member.ResolveLinkTarget(returnFinalTarget: false) ??
                throw new IOException("The schedule database link could not be resolved.");
            return Resolve(target, depth + 1);
        }
        if (member is DirectoryInfo && !member.Exists)
            throw new DirectoryNotFoundException("The schedule database directory is unavailable.");
        if (member is FileInfo && Directory.Exists(member.FullName))
            throw new IOException("The schedule database path points to a directory.");
        return member;
    }

    // Never unlink a lock file: another process may still hold its inode.
}
