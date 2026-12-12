using System.Text;

namespace LiberCode.Core.Orchestration;

public enum ComposerSlashCandidateKind { Local, Provider, Skill }

public readonly record struct ComposerSlashCandidate(string Name, string Description, ComposerSlashCandidateKind Kind,
    bool LeadingOnly = false, ProviderSkillSearchFields? Skill = null);

public readonly record struct ComposerSlashInvocation(string Name, string RawSuffix)
{
    // Remove only the token's first delimiter. Tabs, intentional leading
    // argument whitespace and the complete remaining message stay intact.
    public string Arguments => RawSuffix.StartsWith("\r\n", StringComparison.Ordinal) ? RawSuffix[2..]
        : RawSuffix.Length == 0 ? "" : RawSuffix[1..];
}

public static class ComposerSlashCommands
{
    /// <summary>Keep slash text exact, including its position; retain the established ordinary-text trim.</summary>
    public static string TextForSubmission(string text) =>
        text.AsSpan().TrimStart().StartsWith("/", StringComparison.Ordinal) ? text : TrimOrdinaryMessage(text);

    /// <summary>Strip leading blank lines and trailing space without changing indentation of multiline text.</summary>
    public static string TrimOrdinaryMessage(string text)
    {
        var afterBlankLines = 0;
        for (var index = 0; index < text.Length && char.IsWhiteSpace(text[index]); index++)
            if (text[index] == '\n') afterBlankLines = index + 1;
        var body = text[afterBlankLines..].TrimEnd();
        return body.Contains('\n') ? body : body.TrimStart();
    }

    /// <summary>Only the leading token can address a provider command. Paths are never commands.</summary>
    public static bool TryParseLeading(string text, out ComposerSlashInvocation invocation)
    {
        invocation = default;
        if (text.Length <= 1 || text[0] != '/') return false;
        var end = 1;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        var name = text.AsSpan(1, end - 1);
        if (name.Length is 0 or > 160 || name.IndexOfAny('/', '\\') >= 0) return false;
        foreach (var ch in name)
            if (char.IsControl(ch)) return false;
        invocation = new(name.ToString(), text[end..]);
        return true;
    }

    /// <summary>A second separator anywhere in the word, including beyond the caret, makes it a path.</summary>
    public static bool IsPathWord(string text, int start, int caret)
    {
        var end = caret;
        while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
        return text.AsSpan(start + 1, end - start - 1).IndexOfAny('/', '\\') >= 0;
    }

    public static bool IsReservedProviderCommand(string name) =>
        name.Equals("model", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("feedback", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("usage-limits", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("compact", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("side", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("btw", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("skill:", StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<T> Rank<T>(IEnumerable<T> source, Func<T, ComposerSlashCandidate> describe,
        string query, bool atPromptStart, int limit = 25)
    {
        if (limit <= 0) return [];
        var normalized = Fold(query.Trim().TrimStart('/'));
        var candidates = source.Select(item => (Item: item, Candidate: describe(item)))
            .Where(pair => atPromptStart || (!pair.Candidate.LeadingOnly && pair.Candidate.Kind != ComposerSlashCandidateKind.Provider));
        if (normalized.Length == 0) return candidates.Take(limit).Select(pair => pair.Item).ToArray();

        var ranked = new List<RankedCandidate<T>>(Math.Min(limit, 25));
        foreach (var (item, candidate) in candidates)
            if (Score(candidate, normalized) is { } score)
                InsertRankedCandidate(ranked, new(item, score, candidate.Kind, Fold(candidate.Name)), limit);
        return ranked.Select(value => value.Item).ToArray();
    }

    internal readonly record struct RankedCandidate<T>(T Item, int Score, ComposerSlashCandidateKind Kind, string TieBreaker);

    /// <summary>Retains only the best rows and preserves source order for identical ranking keys.</summary>
    internal static void InsertRankedCandidate<T>(List<RankedCandidate<T>> ranked, RankedCandidate<T> candidate, int limit)
    {
        if (limit <= 0) return;
        var low = 0;
        var high = ranked.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            var existing = ranked[mid];
            var order = candidate.Score.CompareTo(existing.Score);
            if (order == 0) order = candidate.Kind.CompareTo(existing.Kind);
            if (order == 0) order = string.CompareOrdinal(candidate.TieBreaker, existing.TieBreaker);
            if (order < 0) high = mid;
            else low = mid + 1;
        }
        if (low >= limit) return;
        if (ranked.Count == limit) ranked.RemoveAt(limit - 1);
        ranked.Insert(low, candidate);
    }

    private static int? Score(ComposerSlashCandidate candidate, string query)
    {
        const string nameBoundaries = "-_/";
        var name = Fold(candidate.Name);
        var description = Fold(candidate.Description);
        if (candidate.Kind == ComposerSlashCandidateKind.Skill)
        {
            if (query == "skill") return 0;
            var skillQuery = query.StartsWith("skill:", StringComparison.Ordinal) ? query[6..] : query;
            if (skillQuery.Length == 0) return 0;
            if (candidate.Skill is { } fields)
            {
                var score = ProviderSkillSearch.Score(fields, skillQuery);
                return score == int.MaxValue && !"skill".StartsWith(query, StringComparison.Ordinal) ? null : score;
            }
            var skillScore = Best(
                ScoreText(name, skillQuery, 0, 2, 4, 6, 100, nameBoundaries),
                ScoreText(description, skillQuery, 30, 32, 34, 36, null, " -_/"));
            return skillScore ?? ("skill".StartsWith(query, StringComparison.Ordinal) ? int.MaxValue : null);
        }

        return Best(ScoreText(name, query, 0, 2, 4, 6, 100, nameBoundaries),
            ScoreText(description, query, 20, 22, 24, 26, null, " -_/"));
    }

    private static int? Best(int? first, int? second) =>
        first is not { } a ? second : second is { } b ? Math.Min(a, b) : a;

    private static string Fold(string text)
    {
        // A single unpaired surrogate during IME editing must not close the menu.
        try { return text.Normalize(NormalizationForm.FormC).ToLowerInvariant(); }
        catch (ArgumentException) { return text.ToLowerInvariant(); }
    }

    internal static int? ScoreText(string value, string query, int exact, int prefix, int boundary, int includes,
        int? fuzzy, string markers)
    {
        if (value.Length == 0 || query.Length == 0) return null;
        if (value == query) return exact;
        var penalty = Math.Min(64, Math.Max(0, value.Length - query.Length));
        if (value.StartsWith(query, StringComparison.Ordinal)) return prefix + penalty;

        var index = value.IndexOf(query, StringComparison.Ordinal);
        for (var i = index; i >= 0 && i + query.Length <= value.Length;)
        {
            if (i > 0 && markers.Contains(value[i - 1])) return boundary + i * 2 + penalty;
            var offset = i + 1;
            var next = value.AsSpan(offset).IndexOf(query, StringComparison.Ordinal);
            i = next < 0 ? -1 : offset + next;
        }
        if (index >= 0) return includes + index * 2 + penalty;
        return fuzzy is { } baseScore && ScoreSubsequence(value, query) is { } subsequence
            ? baseScore + subsequence : null;
    }

    internal static int? ScoreSubsequence(string value, string query)
    {
        if (query.Length == 0) return 0;
        if (!Rune.TryGetRuneAt(query, 0, out var nextRune)) return null;
        var penalty = Math.Min(64, Math.Max(0, value.Length - query.Length));
        var queryIndex = 0;
        var first = -1;
        var previousEnd = -1;
        var gaps = 0;
        for (var i = 0; i < value.Length;)
        {
            var pos = i;
            if (!Rune.TryGetRuneAt(value, pos, out var rune)) { i++; continue; }
            i += rune.Utf16SequenceLength;
            if (rune != nextRune) continue;
            if (first < 0) first = pos;
            else gaps += pos - previousEnd;
            previousEnd = i;
            queryIndex += nextRune.Utf16SequenceLength;
            if (queryIndex == query.Length)
                return first * 2 + gaps * 3 + (i - first - query.Length) + penalty;
            if (!Rune.TryGetRuneAt(query, queryIndex, out nextRune)) return null;
        }
        return null;
    }
}
