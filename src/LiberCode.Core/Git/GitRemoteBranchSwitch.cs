namespace LiberCode.Core.Git;

/// <summary>An observed remote-tracking choice, distinct from any similarly named local branch.</summary>
public sealed record GitRemoteBranchChoice(string Remote, string Branch)
{
    public string Label => $"{Remote}/{Branch}";
    public string FullRef => "refs/remotes/" + Label;
}

public sealed partial class GitWorkspaceService
{
    public async Task<IReadOnlyList<GitRemoteBranchChoice>> ListRemoteSwitchBranchesAsync(string directory,
        CancellationToken token)
    {
        if (_machine.IsRemote) return [];
        var remotes = await RunReadOnlyComparisonAsync(directory, ["remote"], token);
        var refs = await RunReadOnlyComparisonAsync(directory,
            ["for-each-ref", "--format=%(refname)%09%(symref)", "refs/remotes"], token);
        if (remotes.ExitCode != 0 || refs.ExitCode != 0) return [];
        var names = remotes.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(name => name.TrimEnd('\r')).Where(name => !name.Any(char.IsControl)).ToArray();
        var choices = new List<GitRemoteBranchChoice>();
        foreach (var line in refs.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.TrimEnd('\r').Split('\t') is not [var full, ""] || !full.StartsWith("refs/remotes/", StringComparison.Ordinal))
                continue;
            var label = full["refs/remotes/".Length..];
            var owners = names.Where(name => label.StartsWith(name + "/", StringComparison.Ordinal)).Take(2).ToArray();
            if (owners is not [var remote]) continue;
            var branch = label[(remote.Length + 1)..];
            if (branch.Length == 0 || branch is "HEAD" || branch.StartsWith('-') || branch.Any(char.IsControl)) continue;
            choices.Add(new(remote, branch));
        }
        return choices;
    }

    private async Task<string[]?> ObserveRemoteSwitchArgumentsAsync(string checkout, GitRemoteBranchChoice choice,
        CancellationToken token)
    {
        if (!(await ListRemoteSwitchBranchesAsync(checkout, token)).Contains(choice)) return null;
        var localRef = "refs/heads/" + choice.Branch;
        var local = await RunReadOnlyComparisonAsync(checkout,
            ["for-each-ref", "--format=%(refname)%09%(upstream)", localRef], token);
        if (local.ExitCode != 0) return null;
        foreach (var line in local.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.TrimEnd('\r').Split('\t') is not [var reference, var upstream] || reference != localRef) continue;
            // Never repoint an existing branch, even when it has no upstream.
            return upstream == choice.FullRef ? ["--", choice.Branch] : [];
        }
        // A local remote-tracking ref alone does not prove it is configured for
        // this remote. Let Git create tracking only from a matching fetch mapping.
        var fetch = await RunReadOnlyComparisonAsync(checkout, ["config", "--get-all", $"remote.{choice.Remote}.fetch"], token);
        if (fetch.ExitCode != 0 || !fetch.StdOut.Split('\n')
            .Select(line => line.TrimEnd('\r').TrimStart('+'))
            .Any(spec => spec == $"refs/heads/*:refs/remotes/{choice.Remote}/*" ||
                spec == $"refs/heads/{choice.Branch}:{choice.FullRef}"))
            return null;
        return ["--track=direct", "-c", choice.Branch, "--", choice.FullRef];
    }
}
