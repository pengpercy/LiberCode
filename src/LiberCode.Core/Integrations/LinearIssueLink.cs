using System.Text.RegularExpressions;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Integrations;

/// <summary>Display identity only. No URL, tracker access or launch permission is derived from an issue key.</summary>
public sealed record LinearIssueLink(string Host, string Workspace, string Scope, string Key)
{
    // Keep the original, case-sensitive path spelling. Do not decode a workspace or
    // turn an escaped/normalized key into a more authoritative-looking identity.
    private static readonly Regex IssueUrl = new(
        @"\A(?i:https://linear\.app)(?::443)?/(?<workspace>[A-Za-z0-9_-]+)/issue/(?<key>(?<scope>[A-Z][A-Z0-9_]*)-[1-9][0-9]*)(?:[/#?]|\z)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static LinearIssueLink? Parse(Uri url)
    {
        const string host = "linear.app";
        if (!url.IsAbsoluteUri || url.Scheme != "https" || url.Host != host ||
            !url.IsDefaultPort || url.UserInfo.Length != 0 || url.OriginalString.Length > AppLinkClassifier.MaximumUrlLength)
            return null;

        var match = IssueUrl.Match(url.OriginalString);
        if (!match.Success) return null;
        var workspace = match.Groups["workspace"].Value;
        var key = match.Groups["key"].Value;
        // A title containing path traversal must not change which issue the actual URL names.
        var prefix = $"/{workspace}/issue/{key}";
        if (url.AbsolutePath != prefix && !url.AbsolutePath.StartsWith(prefix + "/", StringComparison.Ordinal)) return null;
        return new(host, workspace, match.Groups["scope"].Value, key);
    }
}
