using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public sealed record GitRollbackExpectation(
    string CheckoutRoot, string CommonGitDirectory, string BranchReference, string Tip, string Checkpoint)
{
    internal (string Checkout, string CommonDirectory, string WorktreeDirectoryPath, string WorktreeDirectory)? DirectoryIdentity { get; init; }
    internal (string Tip, string Checkpoint)? CapturedCommitPair { get; init; }
}

public enum GitRollbackPreflightStatus
{
    Ready,
    InvalidExpectation,
    CheckoutChanged,
    TipChanged,
    CheckpointMissing,
    CheckpointIsNotAncestor,
    AlreadyAtCheckpoint,
    DirtyCheckout,
    IndexMasksTrackedChanges,
    ExternalFilterConfigured,
    InspectionFailed,
    UnsupportedSubmodules
}

/// <summary>
/// Checks a proposed local rollback without executing it. A successful observation
/// is not authorization or a lock on the checkout; a future write must revalidate.
/// </summary>
public sealed class GitRollbackPreflight
{
    /// <summary>
    /// Captures the local checkout identity to display for confirmation. Null
    /// means the exact checkout cannot be bound; no inspection can proceed.
    /// </summary>
    public async Task<GitRollbackExpectation?> CaptureExpectationAsync(
        string directory, string checkpoint, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCommitId(checkpoint) || NormalizePath(directory) is not { } root || !Directory.Exists(root))
            return null;

        try
        {
            var first = await ReadIdentityAsync(root, cancellationToken);
            if (first is null || first.Tip.Length != checkpoint.Length) return null;
            return first == await ReadIdentityAsync(root, cancellationToken)
                ? first with { Checkpoint = checkpoint, CapturedCommitPair = (first.Tip, checkpoint) }
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    // Captures the current branch commit without writing Git refs, index or objects.
    internal async Task<GitRollbackExpectation?> CaptureCurrentAsync(string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (NormalizePath(directory) is not { } root || !Directory.Exists(root)) return null;
        try
        {
            var bound = await ReadIdentityAsync(root, token);
            return bound is not null && bound == await ReadIdentityAsync(root, token)
                ? bound with { Checkpoint = bound.Tip, CapturedCommitPair = (bound.Tip, bound.Tip) }
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static string? Fingerprint(GitRollbackExpectation? expected) =>
        expected?.DirectoryIdentity is { } identity
            ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', "libercode.git-checkpoint.v1",
                expected.CheckoutRoot, expected.CommonGitDirectory, expected.BranchReference, identity.Checkout,
                identity.CommonDirectory, identity.WorktreeDirectoryPath, identity.WorktreeDirectory))))
            : null;

    public async Task<GitRollbackPreflightStatus> InspectAsync(
        string directory, GitRollbackExpectation expected, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A record copy must not carry an old directory confirmation into a
        // different commit pair. Only capture can bind newly observed HEAD.
        if (expected.DirectoryIdentity is not { } directoryIdentity ||
            expected.CapturedCommitPair is not { } commits ||
            commits.Tip != expected.Tip || commits.Checkpoint != expected.Checkpoint ||
            !IsCommitId(expected.Tip) || !IsCommitId(expected.Checkpoint) ||
            expected.Tip.Length != expected.Checkpoint.Length ||
            expected.BranchReference?.StartsWith("refs/heads/", StringComparison.Ordinal) != true ||
            NormalizePath(directory) is not { } checkout ||
            NormalizePath(expected.CheckoutRoot) is not { } expectedRoot ||
            NormalizePath(expected.CommonGitDirectory) is not { } expectedCommon)
            return GitRollbackPreflightStatus.InvalidExpectation;
        if (!PathComparer.Equals(checkout, expectedRoot) || !Directory.Exists(checkout))
            return GitRollbackPreflightStatus.CheckoutChanged;

        try
        {
            var before = await CheckIdentityAsync();
            if (before != GitRollbackPreflightStatus.Ready) return before;

            var type = await ReadAsync(checkout, ["cat-file", "-t", expected.Checkpoint], cancellationToken);
            if (type.ExitCode != 0)
            {
                // The absence diagnostic can follow an object storage error.
                // Tolerate this unrelated configuration warning, not storage diagnostics.
                const string fsyncDeprecation = "warning: core.fsyncObjectFiles is deprecated; use core.fsync instead";
                var diagnostics = type.StdErr.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.TrimEnd('\r')).Where(line => line != fsyncDeprecation).ToArray();
                return type.ExitCode == 128 && type.StdOut.Length == 0 &&
                    diagnostics is ["fatal: git cat-file: could not get object info"]
                    ? GitRollbackPreflightStatus.CheckpointMissing : GitRollbackPreflightStatus.InspectionFailed;
            }
            if (type.StdOut.TrimEnd('\r', '\n') != "commit")
                return GitRollbackPreflightStatus.CheckpointMissing;
            var ancestry = await ReadAsync(checkout, ["merge-base", "--is-ancestor", expected.Checkpoint, expected.Tip],
                cancellationToken);
            if (ancestry.ExitCode != 0)
                return ancestry.ExitCode == 1 ? GitRollbackPreflightStatus.CheckpointIsNotAncestor :
                    GitRollbackPreflightStatus.InspectionFailed;

            // Status can invoke a repository's configured clean/process
            // filter when the file metadata no longer matches the index.
            var filters = await ReadAsync(checkout, ["config", "--get-regexp", @"^filter\..*\.(clean|process)$"],
                cancellationToken);
            if (filters.ExitCode == 0) return GitRollbackPreflightStatus.ExternalFilterConfigured;
            if (filters.ExitCode != 1) return GitRollbackPreflightStatus.InspectionFailed;

            // A clean porcelain result is insufficient when Git is told
            // to ignore tracked files or intentionally omit them from the tree.
            var index = await ReadAsync(checkout, ["ls-files", "-v", "-z"], cancellationToken);
            if (index.ExitCode != 0) return GitRollbackPreflightStatus.InspectionFailed;
            if (index.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Any(entry => entry[0] == 'S' || char.IsAsciiLetterLower(entry[0])))
                return GitRollbackPreflightStatus.IndexMasksTrackedChanges;

            // Never start status in unreviewed nested repositories: their
            // own configuration can run a clean/process filter. A read-only
            // single-checkout checkpoint cannot account for gitlinks anyway.
            var staged = await ReadAsync(checkout, ["ls-files", "--stage", "-z"], cancellationToken);
            if (staged.ExitCode != 0) return GitRollbackPreflightStatus.InspectionFailed;
            if (staged.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Any(entry => entry.StartsWith("160000 ", StringComparison.Ordinal)))
                return GitRollbackPreflightStatus.UnsupportedSubmodules;

            // Explicit switches override defaults that can hide untracked files.
            // Optional index writes are off.
            var status = await ReadAsync(checkout,
                ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=none"], cancellationToken);
            if (status.ExitCode != 0) return GitRollbackPreflightStatus.InspectionFailed;
            if (status.StdOut.Length != 0) return GitRollbackPreflightStatus.DirtyCheckout;

            var after = await CheckIdentityAsync();
            if (after != GitRollbackPreflightStatus.Ready) return after;
            return string.Equals(expected.Tip, expected.Checkpoint, StringComparison.OrdinalIgnoreCase)
                ? GitRollbackPreflightStatus.AlreadyAtCheckpoint : GitRollbackPreflightStatus.Ready;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return GitRollbackPreflightStatus.InspectionFailed;
        }

        async Task<GitRollbackPreflightStatus> CheckIdentityAsync()
        {
            var current = await ReadIdentityAsync(checkout, cancellationToken);
            if (current is null) return GitRollbackPreflightStatus.CheckoutChanged;
            if (!PathComparer.Equals(current.CheckoutRoot, expectedRoot) ||
                !PathComparer.Equals(current.CommonGitDirectory, expectedCommon) ||
                current.DirectoryIdentity != directoryIdentity ||
                !string.Equals(current.BranchReference, expected.BranchReference, StringComparison.Ordinal))
                return GitRollbackPreflightStatus.CheckoutChanged;
            return string.Equals(current.Tip, expected.Tip, StringComparison.OrdinalIgnoreCase)
                ? GitRollbackPreflightStatus.Ready : GitRollbackPreflightStatus.TipChanged;
        }
    }

    private static async Task<GitRollbackExpectation?> ReadIdentityAsync(string checkout, CancellationToken token)
    {
        var before = await ReadDirectoryIdentityAsync(checkout, token);
        if (before is null) return null;
        var result = await ReadAsync(checkout,
            ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir",
                "--absolute-git-dir", "--symbolic-full-name", "HEAD"], token);
        var fields = result.StdOut.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        if (result.ExitCode != 0 || fields.Length != 4 ||
            NormalizePath(fields[0]) is not { } root || !PathComparer.Equals(root, checkout) ||
            NormalizePath(fields[1]) is not { } common || NormalizePath(fields[2]) is not { } worktree ||
            !fields[3].StartsWith("refs/heads/", StringComparison.Ordinal))
            return null;

        var commonIdentity = await ReadDirectoryIdentityAsync(common, token);
        if (commonIdentity is null) return null;
        // Linked checkouts share objects/refs but have a separate Git directory
        // containing HEAD and index. Bind that route as well as its inode.
        var sharedAndWorktreeAreSame = PathComparer.Equals(common, worktree);
        var worktreeIdentity = sharedAndWorktreeAreSame ? commonIdentity : await ReadDirectoryIdentityAsync(worktree, token);
        if (worktreeIdentity is null) return null;
        var tip = await ReadAsync(checkout, ["rev-parse", "--verify", "HEAD"], token);
        var sha = tip.StdOut.TrimEnd('\r', '\n');
        if (tip.ExitCode != 0 || !IsCommitId(sha) || before != await ReadDirectoryIdentityAsync(root, token) ||
            commonIdentity != await ReadDirectoryIdentityAsync(common, token) ||
            (!sharedAndWorktreeAreSame && worktreeIdentity != await ReadDirectoryIdentityAsync(worktree, token)))
            return null;

        return new(root, common, fields[3], sha, "")
        {
            DirectoryIdentity = (before, commonIdentity, worktree, worktreeIdentity)
        };
    }

    internal static async Task<string?> ReadDirectoryIdentityAsync(string path, CancellationToken token)
    {
        // Directory device/inode distinguish a replacement from the directory
        // that the user confirmed even if its path and all Git objects match.
        // There is no fallback to editable contents or pathname identity.
        string[] options;
        if (OperatingSystem.IsMacOS()) options = ["-L", "-f", "%d:%i", path];
        else if (OperatingSystem.IsLinux()) options = ["-L", "-c", "%d:%i", "--", path];
        else if (OperatingSystem.IsWindows())
        {
            // Open a directory by handle and identify the actual target, not
            // its editable path or the Git data it currently contains.
            using var handle = OpenDirectoryWindows(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            return !handle.IsInvalid && ReadDirectoryIdWindows(handle, 18, out var id, 24) != 0
                ? $"{id.VolumeSerialNumber:X16}:{id.Low:X16}{id.High:X16}"
                : null;
        }
        else return null;

        var start = new ProcessStartInfo("/usr/bin/stat") { WorkingDirectory = path };
        foreach (var arg in options) start.ArgumentList.Add(arg);
        var result = await ProjectMachine.RunProcessAsync(start, null, token);
        var identity = result.StdOut.TrimEnd('\r', '\n');
        var colon = identity.IndexOf(':');
        return result.ExitCode == 0 && colon > 0 && colon < identity.Length - 1 &&
            identity.All(ch => char.IsAsciiDigit(ch) || ch == ':') && identity.LastIndexOf(':') == colon ? identity : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileId
    {
        public ulong VolumeSerialNumber;
        public ulong Low;
        public ulong High;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle OpenDirectoryWindows(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    private static extern int ReadDirectoryIdWindows(SafeFileHandle file, int informationClass,
        out WindowsFileId id, uint size);

    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string? NormalizePath(string? value)
    {
        if (value is null || value.IndexOfAny(['\r', '\n', '\0']) >= 0 || !Path.IsPathFullyQualified(value))
            return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static bool IsCommitId(string? value) =>
        value is { Length: 40 or 64 } && value.All(char.IsAsciiHexDigit);

    private static Task<(int ExitCode, string StdOut, string StdErr)> ReadAsync(
        string checkout, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = checkout };
        // Do not let inherited repository overrides accept a different
        // checkout, index, or replacement object than the user inspected.
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["LC_ALL"] = "C";
        start.Environment["LANGUAGE"] = "C";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        foreach (var arg in new[]
        {
            "--no-optional-locks", "--no-replace-objects",
            "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false",
            "-c", "maintenance.auto=false"
        })
            start.ArgumentList.Add(arg);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return ProjectMachine.RunProcessAsync(start, null, cancellationToken);
    }
}
