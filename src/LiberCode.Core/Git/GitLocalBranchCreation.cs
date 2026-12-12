namespace LiberCode.Core.Git;

public sealed partial class GitWorkspaceService
{
    public static string? NameForNewLocalBranch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 200) return null;
        var name = string.Join('-', input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length == 0 || name.StartsWith('-') || name == "HEAD" || name.EndsWith('.') ||
            name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal) ||
            name.Any(ch => char.IsControl(ch) || "~^:?*[\\".Contains(ch)) ||
            name.Split('/').Any(part => part.Length == 0 || part.StartsWith('.') || part.EndsWith(".lock", StringComparison.Ordinal)))
            return null;
        return name;
    }

    public async Task<bool> CreateLocalBranchAsync(string directory, string name, string expectedBranch,
        Func<bool> stillSelected, CancellationToken token)
    {
        if (_machine.IsRemote || NameForNewLocalBranch(name) != name || !stillSelected()) return false;
        var reference = $"refs/heads/{name}";
        var valid = await RunReadOnlyComparisonAsync(directory, ["check-ref-format", reference], token);
        if (valid.ExitCode != 0 || await GetCurrentBranchAsync(directory, token) != expectedBranch) return false;
        var tip = await RunReadOnlyComparisonAsync(directory,
            ["rev-parse", "--verify", "--end-of-options", $"refs/heads/{expectedBranch}^{{commit}}"], token);
        var objectId = tip.StdOut.TrimEnd('\r', '\n');
        if (tip.ExitCode != 0 || objectId.Length is not (40 or 64) || !objectId.All(char.IsAsciiHexDigit) ||
            await GetCurrentBranchAsync(directory, token) != expectedBranch || !stillSelected()) return false;
        // The full ref and zero old object ID make creation atomic and
        // non-overwriting even when another checkout creates the same branch.
        var result = await _machine.RunAsync(directory, "git",
            ["update-ref", "--no-deref", reference, objectId, new string('0', objectId.Length)], token,
            environment: new Dictionary<string, string>
            {
                ["GIT_NO_LAZY_FETCH"] = "1", ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_NO_REPLACE_OBJECTS"] = "1"
            });
        return result.ExitCode == 0;
    }
}
