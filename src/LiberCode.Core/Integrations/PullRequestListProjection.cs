namespace LiberCode.Core.Integrations;

/// <summary>Orders one already-read native PR list, without loading any further PR fields.</summary>
public static class PullRequestListProjection
{
    public static IReadOnlyList<PullRequestDetail> Rank(IReadOnlyList<PullRequestDetail> items)
    {
        // The exact response URL is only used as a row identity. It never
        // grants access or causes rows from a different host to be combined.
        var seen = new HashSet<(string Repository, int Number, string Url)>();
        return items.OrderByDescending(item => item.UpdatedAt)
            .Where(item => item.Number <= 0 || string.IsNullOrWhiteSpace(item.Url) ||
                seen.Add((item.Repository, item.Number, item.Url)))
            .OrderBy(Tier)
            .ThenByDescending(item => ChangedLines(item) > 0)
            .ThenBy(ChangedLines)
            .ThenByDescending(item => item.UpdatedAt)
            .ToArray();
    }

    // Presentation filter only. Unlike ranking or merge eligibility, a missing
    // rollup stays visible: absence of evidence is not a successful check.
    public static bool MatchesPassingOrUnknownChecks(PullRequestDetail item) =>
        item.Checks?.All(check => !BlocksPassingFilter(check.Status) && !BlocksPassingFilter(check.Conclusion)) != false;

    private static bool BlocksPassingFilter(string value) => value.Trim().ToUpperInvariant() is
        "ACTION_REQUIRED" or "CANCELLED" or "FAILURE" or "ERROR" or "STARTUP_FAILURE" or "TIMED_OUT" or
        "EXPECTED" or "PENDING" or "IN_PROGRESS" or "QUEUED" or "REQUESTED" or "WAITING";

    private static int Tier(PullRequestDetail item)
    {
        if (!string.Equals(item.State, "OPEN", StringComparison.OrdinalIgnoreCase)) return 2;
        // GH's current read returns both CheckRun (status/conclusion) and
        // StatusContext (state only). Unknown or incomplete checks aren't green.
        return item.Checks is { Count: > 0 } checks && checks.All(Passed) ? 0 : 1;
    }

    private static bool Passed(PullRequestCheckItem item) => item.Conclusion.Length == 0
        ? string.Equals(item.Status, "SUCCESS", StringComparison.OrdinalIgnoreCase)
        : string.Equals(item.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(item.Conclusion, "SUCCESS", StringComparison.OrdinalIgnoreCase);

    private static long ChangedLines(PullRequestDetail item) =>
        (long)Math.Max(0, item.Additions) + Math.Max(0, item.Deletions);
}

/// <summary>Filters visible fields locally; ranking itself never removes or replaces an input row.</summary>
public sealed class PullRequestListQuery
{
    private readonly string _needle;
    private readonly string[] _terms;

    public PullRequestListQuery(string? query)
    {
        _needle = Fold(query?.Trim());
        _terms = _needle.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    public bool Matches(PullRequestDetail row)
    {
        if (_terms.Length == 0) return true;
        // The display fallback for a missing author is not a login.
        var text = Fold($"#{row.Number} {row.Title} {row.Repository} {row.HeadRefName} {row.Author}");
        return _terms.All(term => text.Contains(term, StringComparison.Ordinal));
    }

    // Sort the actual row objects, not a second projection keyed by possibly ambiguous PR numbers.
    public IReadOnlyList<T> RankMatches<T>(IEnumerable<T> rows, Func<T, PullRequestDetail> model) =>
        _terms.Length == 0 ? rows.ToArray() :
            rows.OrderByDescending(row => Score(model(row))).ThenByDescending(row => model(row).UpdatedAt).ToArray();

    private int Score(PullRequestDetail row)
    {
        var number = _needle[0] == '#' ? _needle.AsSpan(1) : _needle.AsSpan();
        if (number.SequenceEqual(row.Number.ToString(System.Globalization.CultureInfo.InvariantCulture))) return 100;
        var title = Fold(row.Title);
        if (title == _needle) return 90;
        if (title.Contains(_needle, StringComparison.Ordinal)) return 80;
        if (_terms.Length > 1 && _terms.All(term => title.Contains(term, StringComparison.Ordinal))) return 70;
        if (Fold(row.HeadRefName).Contains(_needle, StringComparison.Ordinal)) return 60;
        if (Fold(row.Author).Contains(_needle, StringComparison.Ordinal)) return 50;
        if (Fold(row.Repository).Contains(_needle, StringComparison.Ordinal)) return 40;
        return _terms.Any(term => title.Contains(term, StringComparison.Ordinal)) ? 30 : 10;
    }

    private static string Fold(string? value)
    {
        var folded = (value ?? "").Replace('\u0130', 'i').ToLowerInvariant().Replace("i\u0307", "i", StringComparison.Ordinal)
            .Replace('ς', 'σ');
        try { return folded.Normalize(); }
        catch (ArgumentException) { return folded; } // Text edits can temporarily split a surrogate pair.
    }
}
