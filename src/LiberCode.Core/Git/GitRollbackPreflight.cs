using System.Diagnostics;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public sealed record GitRollbackExpectation(
    string CheckoutRoot, string CommonGitDirectory, string BranchReference, string Tip, string Checkpoint);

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
    InspectionFailed
}

/// <summary>
/// Checks a proposed local rollback without executing it. A successful observation
/// is not authorization or a lock on the checkout; a future write must revalidate.
/// </summary>
public sealed class GitRollbackPreflight
{
    public async Task<GitRollbackPreflightStatus> InspectAsync(
        string directory, GitRollbackExpectation expected, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCommitId(expected.Tip) || !IsCommitId(expected.Checkpoint) ||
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
            if (type.ExitCode != 0 || type.StdOut.TrimEnd('\r', '\n') != "commit")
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

            // Explicit switches override repository defaults that can hide
            // untracked files or dirty submodules. Optional index writes are off.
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
            var result = await ReadAsync(checkout,
                ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-common-dir", "--symbolic-full-name", "HEAD"],
                cancellationToken);
            var fields = result.StdOut.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
            if (result.ExitCode != 0 || fields.Length != 3 ||
                !PathComparer.Equals(NormalizePath(fields[0]), expectedRoot) ||
                !PathComparer.Equals(NormalizePath(fields[1]), expectedCommon) ||
                !string.Equals(fields[2], expected.BranchReference, StringComparison.Ordinal))
                return GitRollbackPreflightStatus.CheckoutChanged;
            var tip = await ReadAsync(checkout, ["rev-parse", "--verify", "HEAD"], cancellationToken);
            if (tip.ExitCode != 0) return GitRollbackPreflightStatus.InspectionFailed;
            return string.Equals(tip.StdOut.TrimEnd('\r', '\n'), expected.Tip, StringComparison.OrdinalIgnoreCase)
                ? GitRollbackPreflightStatus.Ready : GitRollbackPreflightStatus.TipChanged;
        }
    }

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
