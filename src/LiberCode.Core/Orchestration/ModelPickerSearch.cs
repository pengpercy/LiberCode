using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static partial class ModelPickerSearch
{
    public sealed record Fields(string Name, string Driver, string Provider, string? Slug = null,
        string? ShortName = null, string? SubProvider = null, bool Favorite = false);

    // Port of T3 Code client-runtime/modelSearch and shared/searchRanking (82eacef).
    public static IEnumerable<T> Rank<T>(IEnumerable<T> items, string query, Func<T, Fields> fields)
    {
        var tokens = Tokens(query);
        return items.Select(item =>
        {
            var searchable = fields(item);
            return (Item: item, Score: Score(searchable, tokens), searchable.Favorite);
        }).Where(result => result.Score is not null).OrderBy(result => result.Score)
            .ThenByDescending(result => result.Favorite).Select(result => result.Item);
    }

    // Unlike the full picker, @ shares its result list with files. Every
    // search term must start a word in a displayed name or provider field.
    public static IReadOnlyList<T> RankMentions<T>(IEnumerable<T> items, string query, Func<T, Fields> fields)
    {
        if (query.Length > 256) return [];
        var spaced = Normalize(query).Replace(':', ' ').Replace('/', ' ').Trim();
        var split = spaced.Replace('-', ' ').Trim();
        if (split.Count(ch => !char.IsWhiteSpace(ch)) < 2) return [];

        var candidates = items.Select(item => (Item: item, Fields: fields(item))).ToArray();
        var matches = Search(spaced);
        return matches.Length > 0 || spaced == split ? matches : Search(split);

        T[] Search(string words)
        {
            var terms = Tokens(words);
            var literal = candidates.Where(candidate =>
            {
                var value = candidate.Fields;
                var haystack = Normalize(string.Join(' ', value.Name, value.ShortName, value.SubProvider,
                    value.Driver, value.Provider));
                return terms.All(term => StartsWord(haystack, term));
            });
            return Rank(literal, words, candidate => candidate.Fields).Take(8).Select(row => row.Item).ToArray();
        }

        static bool StartsWord(string text, string term)
        {
            var boundary = true;
            var offset = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (boundary && text.AsSpan(offset).StartsWith(term, StringComparison.Ordinal)) return true;
                boundary = !Rune.IsLetter(rune) && !Rune.IsNumber(rune) && Rune.GetUnicodeCategory(rune) is not
                    (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
                offset += rune.Utf16SequenceLength;
            }
            return false;
        }
    }

    public static string DriverId(ProviderDriverKind driver) => driver switch
    {
        ProviderDriverKind.Claude => "claudeAgent",
        ProviderDriverKind.AcpRegistry => "acpRegistry",
        _ => driver.ToString().ToLowerInvariant()
    };

    private static int? Score(Fields item, string[] tokens)
    {
        if (tokens.Length == 0) return 0;
        var query = string.Join(' ', tokens);
        if (query == string.Join(' ', Tokens(item.Name)) || query == string.Join(' ', Tokens(item.ShortName)))
            return -1000;

        List<string> fields = [Normalize(item.Name)];
        if (!string.IsNullOrEmpty(item.ShortName)) fields.Add(Normalize(item.ShortName));
        if (!string.IsNullOrEmpty(item.SubProvider)) fields.Add(Normalize(item.SubProvider));
        fields.Add(Normalize(item.Driver));
        fields.Add(Normalize(item.Provider));
        fields.Add(Normalize(string.Join(' ', new[] { item.Name, item.ShortName, item.SubProvider, item.Driver, item.Provider }
            .Where(value => !string.IsNullOrEmpty(value)))));
        if (!string.IsNullOrEmpty(item.Slug)) fields.Add(Normalize(item.Slug));

        var score = 0;
        foreach (var token in tokens)
        {
            int? best = null;
            for (var i = 0; i < fields.Count; i++)
                if (Match(fields[i], token, i * 10) is { } candidate && (best is null || candidate < best))
                    best = candidate;
            if (best is null) return null;
            score += best.Value;
        }
        return item.Favorite ? score - 24 : score;
    }

    private static int? Match(string value, string token, int basis)
    {
        if (value.Length == 0) return null;
        if (value == token) return basis;
        if (value.StartsWith(token, StringComparison.Ordinal)) return basis + 2;
        if (" -_/".Any(marker => value.Contains(marker + token, StringComparison.Ordinal))) return basis + 4;
        if (value.Contains(token, StringComparison.Ordinal)) return basis + 6;
        if (token.Length < 3) return null;

        var query = token.EnumerateRunes().ToArray();
        var matched = 0;
        var offset = 0;
        var first = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var end = offset + rune.Utf16SequenceLength;
            if (rune == query[matched])
            {
                if (matched == 0) first = offset;
                if (++matched == query.Length) return basis + 100 + 4 * (end - first - token.Length);
            }
            offset = end;
        }
        return null;
    }

    private static string Normalize(string? value)
    {
        var lowered = (value ?? "").Trim().ToLowerInvariant();
        try { return lowered.Normalize(NormalizationForm.FormC); }
        // A transient incomplete surrogate should not break the whole search.
        catch (ArgumentException) { return lowered; }
    }
    private static string[] Tokens(string? value) => WhiteSpace().Split(Normalize(value)).Where(token => token.Length > 0).ToArray();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}
