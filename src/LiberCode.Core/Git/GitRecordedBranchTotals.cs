using System.Globalization;
using System.Text;

namespace LiberCode.Core.Git;

public sealed record GitRecordedBranchTotals(string BaseLabel, long Insertions, long Deletions);

public sealed partial class GitWorkspaceService
{
    // Only on an explicit branch-picker visit. This is the committed range, not
    // a status scan, a working-tree count or evidence that a push is safe.
    public async Task<GitRecordedBranchTotals?> GetRecordedBranchTotalsAsync(string directory, string branch,
        GitDefaultBranchDelta delta, CancellationToken token = default)
    {
        if (_machine.IsRemote || delta.RecordedTrackingBase is not { } basis ||
            delta.AheadOfDefaultCount <= 0 || basis.Reference != "refs/remotes/" + delta.BaseLabel ||
            string.IsNullOrWhiteSpace(branch) || branch.Any(char.IsControl) ||
            !_machine.IsAbsolute(directory) || !Directory.Exists(directory)) return null;
        var current = "refs/heads/" + branch;
        var local = "refs/heads/" + basis.Local;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            if (await Capture() is not { } observed) return null;
            var ahead = await Read(64, "rev-list", "--count", "--end-of-options", observed.Base + ".." + observed.Head, "--");
            if (ahead.TrimEnd('\r', '\n') != delta.AheadCount.ToString(CultureInfo.InvariantCulture)) return null;
            var common = (await Read(128, "merge-base", observed.Base, observed.Head)).TrimEnd('\r', '\n');
            if (!IsFullObjectId(common)) return null;
            var raw = await Read(128 * 1024, "diff", "--no-relative", "--no-color", "--no-ext-diff", "--no-textconv",
                "--find-renames", "--raw", "--numstat", "-z", common, observed.Head, "--");
            if (ParseTrackedMetadata(raw) is not { Length: > 0 and <= 120 } files ||
                files.Any(f => f.IsBinary || f.IsGitLink || f.LineCountsUnavailable) || await Capture() != observed)
                return null;
            budget.Token.ThrowIfCancellationRequested();
            return new(delta.BaseLabel, files.Sum(f => (long)f.AddedLines), files.Sum(f => (long)f.RemovedLines));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception) { return null; }

        async Task<(string Head, string Base)?> Capture()
        {
            if ((await Read(4096, "symbolic-ref", "--quiet", "HEAD")).TrimEnd('\r', '\n') != current ||
                await Read(4096, "config", "--null", "--get-all", $"branch.{branch}.t3-merge-base") != basis.Local + "\0")
                return null;
            var exact = await _machine.RunLosslessLocalOutputAsync(directory, "git",
                ["config", "--null", "--get-all", $"branch.{branch}.t3-merge-base-ref"], budget.Token,
                RefSnapshotEnvironment, 4096);
            if (exact.ExitCode != 1 || exact.StdOut.Length != 0) return null;

            // Check HEAD in the same observation as the object IDs. A switch
            // during the config reads can leave every named ref unchanged.
            var records = await Read(32 * 1024, "for-each-ref",
                "--format=%(refname)%09%(objectname)%09%(upstream)%09%(symref)%09%(HEAD)", current, local, basis.Reference);
            string? head = null, target = null;
            var tracked = false;
            foreach (var record in records.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (record.TrimEnd('\r').Split('\t') is not [var name, var tip, var tracking, "", var marker] ||
                    !IsFullObjectId(tip) || marker != (name == current ? "*" : " "))
                    return null;
                if (name == current && tracking == "") head = tip;
                else if (name == local && tracking == basis.Reference) tracked = true;
                else if (name == basis.Reference) target = tip;
                else return null;
            }
            return tracked && head is not null && target is not null ? (head, target) : null;
        }

        async Task<string> Read(int cap, params string[] args)
        {
            var result = await _machine.RunLosslessLocalOutputAsync(directory, "git", args, budget.Token,
                RefSnapshotEnvironment, cap);
            if (result.ExitCode != 0 || result.StdOut.Length > cap)
                throw new InvalidDataException("Recorded branch comparison unavailable.");
            if (_machine.SupportsLosslessLocalOutput)
                return StrictPatchUtf8.GetString(Encoding.Latin1.GetBytes(result.StdOut));
            if (StrictPatchUtf8.GetByteCount(result.StdOut) > cap)
                throw new InvalidDataException("Recorded branch comparison too large.");
            return result.StdOut;
        }
    }
}
