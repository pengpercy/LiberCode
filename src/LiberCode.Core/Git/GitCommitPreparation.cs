using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitCommitPreparationStatus
{
    Ready, InvalidMessage, NoStagedChanges, IndexBusy, Stale, Unsupported, ReadFailed
}

public sealed record GitPreparedStagedFile(string Status, string RelativePath);

public sealed class GitPreparedCommit
{
    internal GitPreparedCommit(GitRollbackExpectation identity, string indexHash, string message,
        IReadOnlyList<GitPreparedStagedFile> stagedFiles)
    {
        Identity = identity;
        IndexHash = indexHash;
        Message = message;
        StagedFiles = stagedFiles;
    }

    public string Checkout => Identity.CheckoutRoot;
    public string Branch => Identity.BranchReference;
    public string ParentCommit => Identity.Tip;
    public string Message { get; }
    public IReadOnlyList<GitPreparedStagedFile> StagedFiles { get; }
    internal GitRollbackExpectation Identity { get; }
    internal string IndexHash { get; }
}

public sealed record GitCommitPreparationResult(GitCommitPreparationStatus Status, GitPreparedCommit? Plan = null);

/// <summary>
/// Read-only normal-commit preparation for the already staged index.
/// Never stages worktree changes, executes hooks, writes an object, moves a ref or performs a commit.
/// A later executor still needs its own atomic compare-and-write step.
/// </summary>
public sealed class GitCommitPreparation
{
    private const int MaximumIndexBytes = 32 * 1024 * 1024;
    private const int MaximumSummaryLength = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string[] Operations =
    [
        "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD", "rebase-merge", "rebase-apply", "sequencer"
    ];
    private readonly GitRollbackPreflight _identity = new();

    public async Task<GitCommitPreparationResult> PrepareAsync(string checkout, string message,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidMessage(message)) return Result(GitCommitPreparationStatus.InvalidMessage);
        try
        {
            if (!Path.IsPathFullyQualified(checkout) || !Directory.Exists(checkout))
                return Result(GitCommitPreparationStatus.Unsupported);
            var observed = await CaptureIdentityAsync(checkout, token);
            if (observed?.DirectoryIdentity is not { } directory)
                return Result(GitCommitPreparationStatus.Unsupported);
            checkout = observed.CheckoutRoot;
            var index = Path.Combine(directory.WorktreeDirectoryPath, "index");
            var initial = await InspectIndexAsync(checkout, directory.WorktreeDirectoryPath, index, token);
            if (initial.Status != GitCommitPreparationStatus.Ready || initial.Hash is not { } indexHash)
                return Result(initial.Status);

            // Parse the same bytes we pinned, never an index from an
            // intervening writer. --cached also excludes all unstaged content.
            var snapshot = Directory.CreateTempSubdirectory("libercode-commit-prepare-");
            IReadOnlyList<GitPreparedStagedFile>? files;
            try
            {
                var reviewIndex = Path.Combine(snapshot.FullName, "index");
                if (!await IsRegularFileAsync(index, token)) return Result(GitCommitPreparationStatus.Stale);
                File.Copy(index, reviewIndex);
                if (await HashIndexAsync(reviewIndex, token) != indexHash) return Result(GitCommitPreparationStatus.Stale);
                var raw = await RunGitAsync(checkout,
                    ["diff", "--cached", "--name-status", "-z", "--no-renames", "--no-relative",
                    "--no-ext-diff", "--no-textconv", "--ignore-submodules=dirty", observed.Tip, "--"], token, reviewIndex);
                files = raw.ExitCode == 0 ? ParseStatus(raw.StdOut) : null;
            }
            finally { snapshot.Delete(recursive: true); }
            if (files is null) return Result(GitCommitPreparationStatus.ReadFailed);

            var last = await InspectIndexAsync(checkout, directory.WorktreeDirectoryPath, index, token);
            if (last.Status != GitCommitPreparationStatus.Ready) return Result(last.Status);
            if (last.Hash != indexHash || await CaptureIdentityAsync(checkout, token) != observed)
                return Result(GitCommitPreparationStatus.Stale);
            if (files.Count == 0) return Result(GitCommitPreparationStatus.NoStagedChanges);

            return new(GitCommitPreparationStatus.Ready, new(observed, indexHash, message, files));
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            return Result(GitCommitPreparationStatus.ReadFailed);
        }
    }

    /// <summary>Checks whether the exact prepared commit still denotes the same staged content.</summary>
    public async Task<GitCommitPreparationStatus> RevalidateAsync(GitPreparedCommit plan, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (plan.Identity.DirectoryIdentity is not { } directory ||
                await CaptureIdentityAsync(plan.Checkout, token) != plan.Identity)
                return GitCommitPreparationStatus.Stale;
            var current = await InspectIndexAsync(plan.Checkout, directory.WorktreeDirectoryPath,
                Path.Combine(directory.WorktreeDirectoryPath, "index"), token);
            if (current.Status != GitCommitPreparationStatus.Ready) return current.Status;
            return current.Hash == plan.IndexHash && await CaptureIdentityAsync(plan.Checkout, token) == plan.Identity
                ? GitCommitPreparationStatus.Ready : GitCommitPreparationStatus.Stale;
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            return GitCommitPreparationStatus.ReadFailed;
        }
    }

    private async Task<GitRollbackExpectation?> CaptureIdentityAsync(string checkout, CancellationToken token)
    {
        var tip = await RunGitAsync(checkout, ["rev-parse", "--verify", "HEAD^{commit}"], token);
        var head = tip.StdOut.TrimEnd('\r', '\n');
        if (tip.ExitCode != 0 || head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit)) return null;
        var bound = await _identity.CaptureExpectationAsync(checkout, head, token);
        return bound?.Tip == head ? bound : null;
    }

    private static async Task<(GitCommitPreparationStatus Status, string? Hash)> InspectIndexAsync(
        string checkout, string gitDir, string index, CancellationToken token)
    {
        if (Exists(index + ".lock")) return (GitCommitPreparationStatus.IndexBusy, null);
        if (HasOperationInProgress(gitDir))
            return (GitCommitPreparationStatus.Unsupported, null);
        if (!Exists(index)) return (GitCommitPreparationStatus.NoStagedChanges, null);

        // Reject non-ordinary indexes before handing the path to Git.
        if (!await IsRegularFileAsync(index, token)) return (GitCommitPreparationStatus.Unsupported, null);
        foreach (var key in new[] { "core.splitIndex", "index.sparse" })
        {
            var setting = await RunGitAsync(checkout, ["config", "--get", key], token);
            if (setting.ExitCode != 1 && (setting.ExitCode != 0 ||
                setting.StdOut.Trim() is not ("false" or "no" or "off" or "0")))
                return (GitCommitPreparationStatus.Unsupported, null);
        }
        var shared = await RunGitAsync(checkout, ["rev-parse", "--shared-index-path"], token);
        if (shared.ExitCode != 0) return (GitCommitPreparationStatus.ReadFailed, null);
        if (shared.StdOut.Length != 0) return (GitCommitPreparationStatus.Unsupported, null);
        var unresolved = await RunGitAsync(checkout, ["ls-files", "--unmerged", "-z"], token);
        if (unresolved.ExitCode != 0) return (GitCommitPreparationStatus.ReadFailed, null);
        if (unresolved.StdOut.Length != 0) return (GitCommitPreparationStatus.Unsupported, null);

        var hash = await HashIndexAsync(index, token);
        if (hash is null) return (GitCommitPreparationStatus.Unsupported, null);
        return Exists(index + ".lock") ? (GitCommitPreparationStatus.IndexBusy, null) :
            (GitCommitPreparationStatus.Ready, hash);
    }

    private static async Task<string?> HashIndexAsync(string path, CancellationToken token)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return input.Length is > 0 and <= MaximumIndexBytes
            ? Convert.ToHexString(await SHA256.HashDataAsync(input, token)) : null;
    }

    private static IReadOnlyList<GitPreparedStagedFile>? ParseStatus(string raw)
    {
        if (raw.Length == 0) return [];
        if (raw.Length > MaximumSummaryLength || raw[^1] != '\0' || raw.Contains('\uFFFD')) return null;
        var items = raw.Split('\0');
        if (items.Length % 2 == 0) return null;
        var result = new List<GitPreparedStagedFile>((items.Length - 1) / 2);
        for (var i = 0; i + 1 < items.Length; i += 2)
        {
            if (items[i] is not ("A" or "D" or "M" or "T") || items[i + 1].Length == 0) return null;
            result.Add(new(items[i], items[i + 1]));
        }
        return result.AsReadOnly();
    }

    private static bool ValidMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message) || message.Length > 64 * 1024 ||
            message.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'))) return false;
        var end = message.AsSpan().IndexOfAny('\r', '\n');
        if (end >= 0 && message.AsSpan(0, end).IsWhiteSpace()) return false;
        try { return Utf8.GetByteCount(message) <= 64 * 1024; }
        catch (EncoderFallbackException) { return false; }
    }

    internal static bool HasOperationInProgress(string gitDirectory) =>
        Operations.Any(operation => Exists(Path.Combine(gitDirectory, operation)));

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static async Task<bool> IsRegularFileAsync(string path, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
            return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) == 0;
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return false;
        var start = new ProcessStartInfo("/usr/bin/stat");
        start.Environment["LC_ALL"] = "C";
        string[] args = OperatingSystem.IsMacOS() ? ["-f", "%HT", path] : ["-c", "%F", "--", path];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        var stat = await ProjectMachine.RunProcessAsync(start, null, token);
        return stat.ExitCode == 0 && stat.StdOut.TrimEnd('\r', '\n') is "regular file" or "Regular File";
    }

    private static GitCommitPreparationResult Result(GitCommitPreparationStatus status) => new(status);

    private static bool IsReadFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException;

    private static Task<(int ExitCode, string StdOut, string StdErr)> RunGitAsync(string root, string[] args,
        CancellationToken token, string? indexPath = null)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["LC_ALL"] = "C";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_ATTR_NOSYSTEM"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        if (indexPath is not null) start.Environment["GIT_INDEX_FILE"] = indexPath;
        foreach (var argument in new[] { "--literal-pathspecs", "-c", "core.fsmonitor=false",
            "-c", "core.untrackedCache=false", "-c", "maintenance.auto=false" }.Concat(args))
            start.ArgumentList.Add(argument);
        return ProjectMachine.RunProcessAsync(start, null, token);
    }
}
