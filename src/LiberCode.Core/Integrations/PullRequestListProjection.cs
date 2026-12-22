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
    // Match the mounted search box's input limit. Programmatic longer values
    // retain the old literal behavior rather than parsing a truncated query.
    private const int MaximumQualifierQueryLength = 160;

    private readonly string _needle;
    private readonly string[] _terms;
    private readonly LabelQualifier[] _labels;

    private readonly record struct LabelQualifier(string[] Alternatives, bool Excluded);

    public PullRequestListQuery(string? query)
    {
        var source = query?.Trim() ?? "";
        var (text, labels) = ReadLabelQualifiers(source);
        _needle = Fold(text);
        _terms = _needle.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _labels = labels;
    }

    public bool Matches(PullRequestDetail row)
    {
        if (_labels.Length != 0)
        {
            // Null means no observed label metadata; it is not a confirmed
            // empty list, including when the query only excludes labels.
            if (row.Labels is not { } labels) return false;
            foreach (var qualifier in _labels)
            {
                var present = labels.Any(label => qualifier.Alternatives.Contains(Fold(label), StringComparer.Ordinal));
                if (present == qualifier.Excluded) return false;
            }
        }
        if (_terms.Length == 0) return true;
        // The display fallback for a missing author is not a login.
        var text = Fold($"#{row.Number} {row.Title} {row.Repository} {row.HeadRefName} {row.Author}");
        return _terms.All(term => text.Contains(term, StringComparison.Ordinal));
    }

    private static (string Text, LabelQualifier[] Labels) ReadLabelQualifiers(string source)
    {
        if (source.Length > MaximumQualifierQueryLength ||
            !source.Contains("label:", StringComparison.OrdinalIgnoreCase))
            return (source, []);

        var qualifiers = new List<LabelQualifier>();
        var remaining = new System.Text.StringBuilder(source.Length);
        var copiedThrough = 0;
        for (var start = 0; start < source.Length;)
        {
            if (char.IsWhiteSpace(source[start]))
            {
                start++;
                continue;
            }

            var end = start;
            var inQuotes = false;
            while (end < source.Length && (inQuotes || !char.IsWhiteSpace(source[end])))
            {
                if (source[end] == '"') inQuotes = !inQuotes;
                end++;
            }

            if (!inQuotes && TryReadLabelQualifier(source.AsSpan(start, end - start), out var qualifier))
            {
                remaining.Append(source, copiedThrough, start - copiedThrough);
                copiedThrough = end;
                qualifiers.Add(qualifier);
            }
            start = end;
        }

        if (qualifiers.Count == 0) return (source, []);
        remaining.Append(source, copiedThrough, source.Length - copiedThrough);
        // The separators around removed tokens should not degrade the title
        // rank of the remaining text. Untouched literal queries keep their rank.
        var text = string.Join(" ", remaining.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (text, qualifiers.ToArray());
    }

    private static bool TryReadLabelQualifier(ReadOnlySpan<char> token, out LabelQualifier qualifier)
    {
        qualifier = default;
        var excluded = token[0] == '-';
        if (excluded) token = token[1..];
        const string prefix = "label:";
        if (!token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var value = token[prefix.Length..];
        if (value.IsEmpty) return false;
        var quoted = value[0] == '"';
        if (quoted)
        {
            if (value.Length < 3 || value[^1] != '"') return false;
            value = value[1..^1];
        }

        if (value.Contains('"') || value.Trim().IsEmpty) return false;
        foreach (var ch in value)
            if (char.IsControl(ch)) return false;
        if (!quoted && value.Contains(','))
        {
            // Each positive token is one OR group; tokens are still ANDed.
            // Do not reinterpret a negative or malformed group as a label.
            if (excluded) return false;
            var alternatives = value.ToString().Split(',');
            for (var i = 0; i < alternatives.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(alternatives[i])) return false;
                alternatives[i] = Fold(alternatives[i]);
            }
            qualifier = new(alternatives, false);
        }
        else qualifier = new([Fold(value.ToString())], excluded);
        return true;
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
