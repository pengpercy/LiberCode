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
    // Match the mounted search box's input limit. Longer programmatic values
    // keep old literal behavior unless an author-like spelling is present;
    // that ambiguous unsupported qualifier is conservatively refused.
    private const int MaximumQualifierQueryLength = 160;

    private readonly string _needle;
    private readonly string[] _terms;
    private readonly LabelQualifier[] _labels;
    private readonly string? _author;
    private readonly bool _invalidAuthor;

    private readonly record struct LabelQualifier(string[] Alternatives, bool Excluded);

    public PullRequestListQuery(string? query)
    {
        var source = query?.Trim() ?? "";
        // A whole quoted decimal string is still local search text. Keep
        // the caller's raw query untouched; this does not grant a canonical
        // PR lookup or interpret quotes within any qualifier or other text.
        if (IsWholeQuotedNumber(source)) source = source[1..^1];
        var (text, labels, author, invalidAuthor) = ReadQualifiers(source);
        _needle = Fold(text);
        _terms = _needle.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _labels = labels;
        _author = author;
        _invalidAuthor = invalidAuthor;
    }

    private static bool IsWholeQuotedNumber(string source)
    {
        if (source.Length is < 3 or > MaximumQualifierQueryLength || source[0] != '"' || source[^1] != '"')
            return false;
        foreach (var digit in source.AsSpan(1, source.Length - 2))
            if (digit is < '0' or > '9') return false;
        return true;
    }

    public bool Matches(PullRequestDetail row)
    {
        // Only a literal observed login on an already-loaded row can match.
        // Offline/missing, malformed and account-relative authors never count.
        if (_invalidAuthor || (_author is { } author &&
            (!IsExplicitLogin(row.Author.AsSpan()) || !string.Equals(row.Author, author, StringComparison.OrdinalIgnoreCase))))
            return false;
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

    private static (string Text, LabelQualifier[] Labels, string? Author, bool InvalidAuthor) ReadQualifiers(string source)
    {
        // A single ordinal search, never a partial or unbounded qualifier
        // tokenizer. Even a quoted author-like substring in an overlong
        // programmatic query fails closed rather than matching a title decoy.
        var hasAuthorSpelling = source.Contains("author:", StringComparison.OrdinalIgnoreCase);
        if (source.Length > MaximumQualifierQueryLength)
            return hasAuthorSpelling ? ("", [], null, true) : (source, [], null, false);
        if (!hasAuthorSpelling && !source.Contains("label:", StringComparison.OrdinalIgnoreCase))
            return (source, [], null, false);

        var qualifiers = new List<LabelQualifier>();
        string? author = null;
        bool sawAuthor = false, invalidAuthor = false;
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

            var token = source.AsSpan(start, end - start);
            if (token.StartsWith("author:", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("-author:", StringComparison.OrdinalIgnoreCase))
            {
                // This native slice admits one explicit login only. Never
                // guess precedence, resolve @me, interpret a negation or
                // let unsupported author syntax become a title-only match.
                if (sawAuthor || inQuotes || token[0] == '-' ||
                    !IsExplicitLogin(token[7..]) || token[7..].Equals("me", StringComparison.OrdinalIgnoreCase))
                    invalidAuthor = true;
                else author = token[7..].ToString();
                sawAuthor = true;
                remaining.Append(source, copiedThrough, start - copiedThrough);
                copiedThrough = end;
            }
            else if (!inQuotes && TryReadLabelQualifier(token, out var qualifier))
            {
                remaining.Append(source, copiedThrough, start - copiedThrough);
                copiedThrough = end;
                qualifiers.Add(qualifier);
            }
            start = end;
        }

        if (qualifiers.Count == 0 && !sawAuthor) return (source, [], null, false);
        remaining.Append(source, copiedThrough, source.Length - copiedThrough);
        // The separators around removed tokens should not degrade the title
        // rank of the remaining text. Untouched literal queries keep their rank.
        var text = string.Join(" ", remaining.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (text, qualifiers.ToArray(), author, invalidAuthor);
    }

    private static bool IsExplicitLogin(ReadOnlySpan<char> value)
    {
        // Bounded ordinary ASCII login. Bot suffixes, quoted/escaped aliases,
        // arbitrary Unicode, padding and account-relative forms aren't this route.
        if (value.IsEmpty || value.Length > 39 || !char.IsAsciiLetterOrDigit(value[0]) ||
            !char.IsAsciiLetterOrDigit(value[^1])) return false;
        var hyphen = false;
        foreach (var ch in value)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && (ch != '-' || hyphen)) return false;
            hyphen = ch == '-';
        }
        return true;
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
