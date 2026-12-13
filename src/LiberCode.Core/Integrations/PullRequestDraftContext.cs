using System.Globalization;

namespace LiberCode.Core.Integrations;

/// <summary>Builds local, inert composer context from validated repository identity and status only.</summary>
public static class PullRequestDraftContext
{
    public static string? CanonicalFailedChecksUrl(PullRequestDetail pullRequest, string boundRepository)
    {
        return pullRequest.Checks?.Any(IsFailed) == true ? CanonicalOpenPullRequestUrl(pullRequest, boundRepository) : null;

        static bool IsFailed(PullRequestCheckItem check)
        {
            if (check.Status.Equals("COMPLETED", StringComparison.OrdinalIgnoreCase))
                return check.Conclusion.ToUpperInvariant() is "FAILURE" or "TIMED_OUT" or "STARTUP_FAILURE" or "CANCELLED" or "ERROR";
            return check.Conclusion.Length == 0 && check.Status.ToUpperInvariant() is "FAILURE" or "ERROR";
        }
    }

    public static string? CanonicalOpenPullRequestUrl(PullRequestDetail pullRequest, string boundRepository)
    {
        if (!pullRequest.HasObservedOpenState || pullRequest.Number <= 0 ||
            boundRepository.Split('/') is not ["github.com", var owner, var repo] ||
            !IsComponent(owner) || !IsComponent(repo))
            return null;
        var expected = string.Concat("https://github.com/", owner, "/", repo, "/pull/",
            pullRequest.Number.ToString(CultureInfo.InvariantCulture));
        // Never carry arbitrary PR metadata into the authored message.
        return string.Equals(pullRequest.Url, expected, StringComparison.OrdinalIgnoreCase) ? expected : null;

        static bool IsComponent(string value) => value is { Length: > 0 and <= 100 } and not "." and not ".." &&
            value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');
    }
}
