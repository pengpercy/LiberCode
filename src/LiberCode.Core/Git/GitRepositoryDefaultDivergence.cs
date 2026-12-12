using System.Globalization;

namespace LiberCode.Core.Git;

/// <summary>Local commit divergence from the repository default, independent of current upstream.</summary>
public sealed record GitRepositoryDefaultDelta(string Label, int Ahead);

public sealed partial class GitWorkspaceService
{
    public async Task<GitRepositoryDefaultDelta?> GetRepositoryDefaultDeltaAsync(string directory, string branch,
        CancellationToken token = default)
    {
        if (_machine.IsRemote || string.IsNullOrWhiteSpace(branch) || branch == "HEAD" || branch.Any(char.IsControl))
            return null;
        var refs = await ReadComparisonRefsAsync(directory, token);
        if (refs.PrimaryRemote is not { } remote) return null;
        var local = "refs/heads/" + branch;
        if (!refs.Choices.Any(choice => choice.FullName == local)) return null;

        var prefix = $"refs/remotes/{remote}/";
        var basis = refs.Choices.FirstOrDefault(choice => choice.FullName == refs.DefaultRemote);
        if (basis is null)
        {
            // A local push need not populate remote HEAD. Accept an unambiguous
            // conventional remote-tracking ref, never a local branch or a fetch.
            var conventional = refs.Choices.Where(choice =>
                choice.FullName == prefix + "main" || choice.FullName == prefix + "master").Take(2).ToArray();
            if (conventional is not [var single]) return null;
            basis = single;
        }
        if (basis.FullName is not { } name || !name.StartsWith(prefix, StringComparison.Ordinal)) return null;

        var result = await RunReadOnlyComparisonAsync(directory,
            ["rev-list", "--count", "--end-of-options", name + ".." + local, "--"], token);
        return result.ExitCode == 0 &&
            int.TryParse(result.StdOut.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ahead)
            ? new(basis.Label, ahead) : null;
    }
}
