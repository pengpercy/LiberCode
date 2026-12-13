using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Git;

public enum GitBranchRenameStatus { Refused, Cancelled, Collision, Uncertain, Renamed, UnsupportedRefProbe }

public sealed record GitBranchRenameResult(GitBranchRenameStatus Status, string? Branch = null);

/// <summary>One explicit rename of the current local branch in an ordinary primary checkout.</summary>
public static class GitLocalBranchRename
{
    // Never repair or reinterpret the user's input. Keep the confirmation unambiguous.
    public static bool CanRequest(string current, string target) =>
        Exact(current) && Exact(target) && !current.Equals(target, StringComparison.OrdinalIgnoreCase);

    private static bool Exact(string name) => name is { Length: > 0 and <= 200 } &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '/' or '.') &&
        !name.StartsWith("refs/", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("remotes/", StringComparison.OrdinalIgnoreCase) &&
        !name.Equals("HEAD", StringComparison.OrdinalIgnoreCase) &&
        GitWorkspaceService.NameForNewLocalBranch(name) == name;

    // Only a usage failure naming this exact option is a compatibility diagnosis.
    // Unknown errors, damaged refs and unavailable repositories remain ordinary refusals.
    private static bool UnsupportedProbe((int ExitCode, string StdOut, string StdErr) result) =>
        result.ExitCode == 129 && result.StdOut.Length == 0 &&
        result.StdErr.Split('\n', 2)[0].TrimEnd('\r') is
            "error: unknown option `exists'" or "error: unknown option 'exists'" or
            "error: unknown option `--exists'" or "error: unknown option '--exists'";

    internal static async Task<GitBranchRenameResult?> ReviewTargetAsync(
        (int ExitCode, string StdOut, string StdErr) probe, string current, string target,
        Func<bool> stillSelected, Func<string, string, Task<bool>> confirm)
    {
        if (!stillSelected()) return new(GitBranchRenameStatus.Refused);
        if (UnsupportedProbe(probe)) return new(GitBranchRenameStatus.UnsupportedRefProbe);
        if (probe.ExitCode is not (0 or 2)) return new(GitBranchRenameStatus.Refused);
        if (!await confirm(current, target)) return new(GitBranchRenameStatus.Cancelled);
        if (!stillSelected()) return new(GitBranchRenameStatus.Refused);
        return probe.ExitCode == 0 ? new(GitBranchRenameStatus.Collision) : null;
    }

    public static async Task<GitBranchRenameResult> RenameAsync(string directory, string current, string target,
        Func<bool> stillSelected, Func<IReadOnlyList<GitBusyCheckout>> readBusy,
        Func<string, string, Task<bool>> confirm, CancellationToken token)
    {
        GitBranchRenameResult refused = new(GitBranchRenameStatus.Refused);
        GitBranchRenameResult uncertain = new(GitBranchRenameStatus.Uncertain);
        if (!CanRequest(current, target) || !Path.IsPathFullyQualified(directory) || !stillSelected()) return refused;
        var sent = false;
        try
        {
            var preflight = new GitRollbackPreflight();
            GitRollbackExpectation pinned;
            var targetRef = "refs/heads/" + target;
            (int ExitCode, string StdOut, string StdErr) originalTarget;
            using (var capture = Budget(token))
            {
                if (await preflight.CaptureCurrentAsync(directory, capture.Token) is not { } observed ||
                    observed.BranchReference != "refs/heads/" + current ||
                    observed.DirectoryIdentity is not { } ids ||
                    !ProjectMachine.Local.SamePath(observed.CommonGitDirectory, Path.Combine(observed.CheckoutRoot, ".git")) ||
                    !ProjectMachine.Local.SamePath(observed.CommonGitDirectory, ids.WorktreeDirectoryPath) ||
                    !stillSelected()) return refused;
                pinned = observed;
                originalTarget = await LocalGit(pinned.CheckoutRoot, capture.Token, "show-ref", "--exists", targetRef);
            }
            var root = pinned.CheckoutRoot;
            var common = pinned.CommonGitDirectory;
            if (await ReviewTargetAsync(originalTarget, current, target, stillSelected, confirm) is { } stopped)
                return stopped;

            // Never hold a repository lease during user interaction. Recheck all write inputs after admission.
            using var limit = Budget(token);
            var ct = limit.Token;
            var manager = new WorktreeManager();
            var admission = await manager.AdmitMutationAsync(root, ct);
            using var lease = admission.Lease;
            if (!admission.Allowed || !stillSelected() ||
                await preflight.CaptureCurrentAsync(root, ct) != pinned ||
                !await manager.IsExactBranchNameAsync(root, current, ct) ||
                !await manager.IsExactBranchNameAsync(root, target, ct)) return refused;
            var git = new GitWorkspaceService();
            var busy = readBusy().ToArray();
            if (busy.Length > 32) return refused;
            foreach (var entry in busy)
            {
                if (!Path.IsPathFullyQualified(entry.WorkingDirectory) ||
                    await git.GetCommonGitDirectoryAsync(entry.WorkingDirectory, ct) is not { } other ||
                    await GitRollbackPreflight.ReadDirectoryIdentityAsync(other, ct) is not { } id ||
                    id == pinned.DirectoryIdentity!.Value.CommonDirectory) return refused;
            }
            // Reject linked, managed and duplicate checkouts rather than move someone else's HEAD.
            if ((File.GetAttributes(common) & FileAttributes.ReparsePoint) != 0 ||
                !await GitCommitPreparation.IsRegularFileAsync(Path.Combine(common, "config"), ct) ||
                !await GitCommitPreparation.IsRegularFileAsync(Path.Combine(common, "HEAD"), ct) ||
                await git.ListWorktreesAsync(root, ct) is not [var only] ||
                !ProjectMachine.Local.SamePath(only.Path, root) || only.HeadSha != pinned.Tip || only.Branch != current)
                return refused;

            var hooks = Directory.CreateTempSubdirectory("libercode-rename-hooks-");
            try
            {
                var exists = await Git("show-ref", "--exists", targetRef);
                if (UnsupportedProbe(exists)) return new(GitBranchRenameStatus.UnsupportedRefProbe);
                if (exists.ExitCode == 0) return new(GitBranchRenameStatus.Collision);
                // Git versions that cannot distinguish absence from an error do not qualify.
                if (exists.ExitCode != 2 ||
                    (await Git("show-ref", "--exists", "refs/remotes/" + target)).ExitCode != 2 ||
                    (await Git("config", "--name-only", "--get-regexp",
                    @"^branch\." + target.Replace(".", "[.]", StringComparison.Ordinal) + @"\.")).ExitCode != 1)
                    return refused;
                var upstream = await ReadUpstream(current);
                if (upstream is null || await preflight.CaptureCurrentAsync(root, ct) != pinned ||
                    !await AtTip(pinned.BranchReference) || GitCommitPreparation.HasOperationInProgress(common) ||
                    File.Exists(Path.Combine(common, "config.lock")) || !busy.SequenceEqual(readBusy()) ||
                    !stillSelected()) return refused;

                // No checkout, force, fallback or retry. Git owns the ref/reflog and branch config move.
                sent = true;
                var result = await Git("branch", "-m", "--", current, target);
                if (result.ExitCode != 0 || (await Git("show-ref", "--exists", pinned.BranchReference)).ExitCode != 2 ||
                    await ReadUpstream(target) != upstream ||
                    await preflight.CaptureCurrentAsync(root, ct) != (pinned with { BranchReference = targetRef }) ||
                    !await AtTip(targetRef)) return uncertain;
                return new(GitBranchRenameStatus.Renamed, target);

                async Task<bool> AtTip(string reference)
                {
                    var symbolic = await Git("symbolic-ref", "--no-recurse", "HEAD");
                    if (symbolic.ExitCode != 0 || symbolic.StdOut.TrimEnd('\r', '\n') != reference) return false;
                    var row = await Git("for-each-ref", "--count=2", "--format=%(HEAD)|%(refname)|%(objecttype)|%(objectname)|%(symref)", reference);
                    return row.ExitCode == 0 && row.StdOut.TrimEnd('\r', '\n') == $"*|{reference}|commit|{pinned.Tip}|";
                }

                async Task<(string Remote, string Merge)?> ReadUpstream(string name)
                {
                    var remote = await Git("config", "--null", "--get-all", $"branch.{name}.remote");
                    var merge = await Git("config", "--null", "--get-all", $"branch.{name}.merge");
                    return remote.ExitCode is 0 or 1 && merge.ExitCode is 0 or 1 ? (remote.StdOut, merge.StdOut) : null;
                }

                Task<(int ExitCode, string StdOut, string StdErr)> Git(params string[] args) =>
                    LocalGit(root, ct, ["-c", "core.hooksPath=" + hooks.FullName, .. args]);
            }
            finally
            {
                try { hooks.Delete(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return sent ? uncertain : refused;
        }

        static CancellationTokenSource Budget(CancellationToken parent)
        {
            var limit = CancellationTokenSource.CreateLinkedTokenSource(parent);
            limit.CancelAfter(TimeSpan.FromSeconds(8));
            return limit;
        }
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> LocalGit(string root,
        CancellationToken ct, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["LC_ALL"] = "C";
        start.Environment["LANGUAGE"] = "C";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        start.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return ProjectMachine.RunProcessAsync(start, null, ct, Encoding.UTF8, 16 * 1024);
    }
}
