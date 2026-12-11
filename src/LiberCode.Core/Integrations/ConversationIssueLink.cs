using System.Globalization;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Integrations;

public sealed record ConversationIssueLink(string Scope, int Number, string Url)
{
    public string Tracker => "github";
    public string Key => Number.ToString(CultureInfo.InvariantCulture);
    public string Repository => $"github.com/{Scope}";

    public static bool TryParse(Uri url, out ConversationIssueLink target)
    {
        target = null!;
        if (!url.IsAbsoluteUri || url.Scheme != "https" || url.IdnHost != "github.com" ||
            !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.AbsolutePath.TrimEnd('/').Split('/') is not ["", var owner, var repo, "issues", var leaf] ||
            !int.TryParse(leaf, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number <= 0 ||
            ComposerPullRequestMatches.Repository.FromVerifiedRoute($"github.com/{owner}/{repo}") is not { } scope) return false;
        var canonical = $"https://github.com/{scope.Path}/issues/{number.ToString(CultureInfo.InvariantCulture)}";
        if (!url.OriginalString.Equals(canonical, StringComparison.OrdinalIgnoreCase) &&
            !url.OriginalString.Equals(canonical + "/", StringComparison.OrdinalIgnoreCase)) return false;
        target = new(scope.Path, number, canonical);
        return true;
    }
}

public sealed record ConversationIssueDetail(string Title, string State, string Body);
