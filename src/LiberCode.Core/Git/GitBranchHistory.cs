namespace LiberCode.Core.Git;

public sealed record GitBranchHistoryCommit(string Sha, string Subject, string CommittedAt);
public sealed record GitBranchHistory(IReadOnlyList<GitBranchHistoryCommit> Commits, bool Truncated);

public sealed partial class GitWorkspaceService
{
    private const int BranchHistoryLimit = 100;
    private const int BranchSubjectLimit = 300;

    private sealed record BranchHistoryRange(string Checkout, string Tip, string BaseTip);

    public async Task<GitBranchHistory?> ReadBranchHistoryAsync(string directory, string branch, string comparisonRef,
        string expectedMergeBase, CancellationToken token)
    {
        if (_machine.IsRemote || !IsFullObjectId(expectedMergeBase) ||
            !(comparisonRef.StartsWith("refs/heads/", StringComparison.Ordinal) ||
              comparisonRef.StartsWith("refs/remotes/", StringComparison.Ordinal)) ||
            comparisonRef.Any(char.IsControl)) return null;

        var range = await InspectRangeAsync();
        if (range is null) return null;
        var result = await RunReadOnlyComparisonAsync(range.Checkout,
            ["log", "-z", "--no-color", "--no-notes", "--no-show-signature", "--format=%H%x00%s%x00%cI",
             $"--max-count={BranchHistoryLimit + 1}", expectedMergeBase + ".." + range.Tip, "--"], token);
        if (result.ExitCode != 0) return null;
        var fields = result.StdOut.Split('\0');
        if (fields.Length % 3 != 1 || fields[^1].Length != 0 || fields.Length > 3 * (BranchHistoryLimit + 1) + 1)
            return null;
        var commits = new List<GitBranchHistoryCommit>(Math.Min(fields.Length / 3, BranchHistoryLimit));
        for (var i = 0; i < fields.Length - 1; i += 3)
        {
            if (!IsFullObjectId(fields[i]) || string.IsNullOrEmpty(fields[i + 2])) return null;
            if (commits.Count == BranchHistoryLimit) continue;
            var subject = fields[i + 1];
            if (subject.Length > BranchSubjectLimit)
            {
                var limit = char.IsHighSurrogate(subject[BranchSubjectLimit - 1]) &&
                    char.IsLowSurrogate(subject[BranchSubjectLimit]) ? BranchSubjectLimit - 1 : BranchSubjectLimit;
                subject = subject[..limit];
            }
            commits.Add(new(fields[i], subject, fields[i + 2]));
        }
        return await InspectRangeAsync() == range ? new(commits, fields.Length / 3 > BranchHistoryLimit) : null;

        async Task<BranchHistoryRange?> InspectRangeAsync()
        {
            if (await GetRepositoryRootAsync(directory, token) is not { } root ||
                !string.Equals(await GetCurrentBranchAsync(root, token), branch, StringComparison.Ordinal))
                return null;
            var head = await ReadCommitAsync(root, "HEAD");
            var basis = await ReadCommitAsync(root, comparisonRef);
            if (head is null || basis is null) return null;
            var mergeBase = await RunReadOnlyComparisonAsync(root, ["merge-base", head, basis], token);
            return mergeBase.ExitCode == 0 &&
                string.Equals(mergeBase.StdOut.TrimEnd('\r', '\n'), expectedMergeBase, StringComparison.OrdinalIgnoreCase)
                ? new(root, head, basis) : null;
        }

        async Task<string?> ReadCommitAsync(string root, string revision)
        {
            var result = await RunReadOnlyComparisonAsync(root,
                ["rev-parse", "--verify", "--end-of-options", revision + "^{commit}"], token);
            var sha = result.StdOut.TrimEnd('\r', '\n');
            return result.ExitCode == 0 && IsFullObjectId(sha) ? sha : null;
        }
    }
}
