using System.Text;

namespace LiberCode.Core.Orchestration;

public enum ComposerSlashCandidateKind { Local, Provider, Skill }

public readonly record struct ComposerSlashCandidate(string Name, string Description, ComposerSlashCandidateKind Kind,
    bool LeadingOnly = false);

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
        name.Equals("plan", StringComparison.OrdinalIgnoreCase) ||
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

        return candidates.Select(pair => (pair.Item, pair.Candidate, Score: Score(pair.Candidate, normalized)))
            .Where(pair => pair.Score is not null)
            .OrderBy(pair => pair.Score).ThenBy(pair => pair.Candidate.Kind)
            .ThenBy(pair => Fold(pair.Candidate.Name), StringComparer.Ordinal)
            .Take(limit).Select(pair => pair.Item).ToArray();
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

    private static int? ScoreText(string value, string query, int exact, int prefix, int boundary, int includes,
        int? fuzzy, string markers)
    {
        if (value.Length == 0) return null;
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
        if (fuzzy is null || !Rune.TryGetRuneAt(query, 0, out var nextRune)) return null;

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
                return fuzzy + first * 2 + gaps * 3 + (i - first - query.Length) + penalty;
            if (!Rune.TryGetRuneAt(query, queryIndex, out nextRune)) return null;
        }
        return null;
    }
}
