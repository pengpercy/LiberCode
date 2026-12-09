using System.Globalization;
using System.Text;
using LiberCode.Core.Integrations;

namespace LiberCode.Core.Orchestration;

/// <summary>Ranks local previously admitted PR snapshots, never infers authorization from URLs or fetches data.</summary>
public static class ComposerPullRequestMatches
{
    public sealed record Repository(string Host, string Path)
    {
        public static Repository? FromVerifiedRoute(string? route)
        {
            if (route is null || route.Split('/') is not [var host, var owner, var repo] ||
                Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.') ||
                !IsComponent(owner) || !IsComponent(repo)) return null;
            return new(host.ToLowerInvariant(), (owner + "/" + repo).ToLowerInvariant());
        }

        private static bool IsComponent(string value) =>
            value.Length is > 0 and <= 255 && value is not ("." or "..") &&
            value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_');
    }

    public readonly record struct Identity(Repository Repository, int Number);
    public sealed record Candidate(Identity Key, string Title, string HeadBranch, DateTimeOffset? UpdatedAt, string Markdown);

    public static Candidate? FromRepositorySnapshot(Repository scope, PullRequestDetail item)
    {
        if (item.Number <= 0 || !ChatWebUrls.TryCreate(item.Url, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length != 0 || !url.IsDefaultPort || url.Fragment.Length != 0 || url.Query.Length != 0 ||
            !scope.Host.Equals(url.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            !scope.Path.Equals(item.Repository.Trim(), StringComparison.OrdinalIgnoreCase) ||
            item.Url.IndexOfAny(['(', ')']) >= 0) return null;

        var number = item.Number.ToString(CultureInfo.InvariantCulture);
        // Compare the supplied spelling, not Uri's normalized AbsolutePath.
        // A detail permalink or an alias must not be admitted as the confirmed root.
        if (url.AbsolutePath.TrimEnd('/').Split('/') is not ["", _, _, "pull", var leaf] || leaf != number)
            return null;
        var root = $"https://{scope.Host}/{scope.Path}/pull/{number}";
        if (!item.Url.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            !item.Url.Equals(root + "/", StringComparison.OrdinalIgnoreCase)) return null;

        return new(new(scope, item.Number), item.Title, item.HeadRefName, item.UpdatedAt, $"[#{number}]({url.AbsoluteUri})");
    }

    public static IReadOnlyList<Candidate> Rank(Repository repository, IEnumerable<Candidate> snapshot,
        IReadOnlyList<Candidate> linked, string query, int limit = 25)
    {
        if (limit <= 0) return [];
        var current = snapshot.Where(item => item.Key.Repository == repository).DistinctBy(item => item.Key).ToArray();
        // Native has one admitted repo per checkout. A foreign candidate must
        // not reach suggestions via this route, including in the linked list.
        var localLinks = linked.Where(item => item.Key.Repository == repository).DistinctBy(item => item.Key).ToArray();
        if (query.All(char.IsAsciiDigit))
        {
            var hasExact = int.TryParse(query.AsSpan().TrimStart('0'), NumberStyles.None, CultureInfo.InvariantCulture, out var number);
            bool Exact(Candidate item) => hasExact && item.Key.Number == number;
            bool Matches(Candidate item) => Exact(item) ||
                item.Key.Number.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal);
            var linkedKeys = localLinks.Where(Matches).Select(item => item.Key).ToHashSet();
            return current.Concat(localLinks).Where(Matches).DistinctBy(item => item.Key)
                .OrderByDescending(Exact).ThenByDescending(item => linkedKeys.Contains(item.Key))
                .ThenByDescending(item => item.UpdatedAt).Take(limit).ToArray();
        }

        var words = Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool TextMatches(Candidate item)
        {
            var search = Fold($"#{item.Key.Number} {item.Title} {item.Key.Repository.Path} {item.HeadBranch}");
            return words.All(word => search.Contains(word, StringComparison.Ordinal));
        }
        var matching = current.Where(TextMatches).OrderByDescending(item => item.UpdatedAt).ToArray();
        var byKey = matching.ToDictionary(item => item.Key);
        var linkedMatches = localLinks.Select(link => byKey.TryGetValue(link.Key, out var currentMatch)
                ? currentMatch : TextMatches(link) ? link : null)
            .OfType<Candidate>().ToArray();
        var visibleLinked = linkedMatches.Select(item => item.Key).ToHashSet();
        return linkedMatches.Concat(matching.Where(item => !visibleLinked.Contains(item.Key))).Take(limit).ToArray();
    }

    private static string Fold(string text) => text.ToLowerInvariant().Replace("i\u0307", "i", StringComparison.Ordinal)
        .Normalize(NormalizationForm.FormC).Replace('ς', 'σ');
}
