using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

public sealed class SettingsSearchRanking(string query)
{
    private readonly string _query = Normalize(query);
    private readonly string[] _tokens = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public int Rank(IEnumerable<string> titles, IEnumerable<string> details)
    {
        if (_tokens.Length == 0) return -1;
        var headings = titles.Select(Normalize).ToArray();
        var fields = headings.Concat(details.Select(Normalize)).ToArray();
        if (!_tokens.All(token => fields.Any(field => field.Contains(token, StringComparison.Ordinal)))) return -1;

        var rank = fields.Any(field => field.Contains(_query, StringComparison.Ordinal)) ? 1 : 0;
        foreach (var heading in headings)
            rank = Math.Max(rank, heading == _query ? 5
                : heading.StartsWith(_query, StringComparison.Ordinal) ? 4
                : heading.Contains(_query, StringComparison.Ordinal) ? 3
                : _tokens.All(token => heading.Contains(token, StringComparison.Ordinal)) ? 2 : 0);
        return rank;
    }

    private static string Normalize(string text)
    {
        // Invalid UTF-16 can appear transiently during native input composition.
        try { text = text.Normalize(NormalizationForm.FormKD); }
        catch (ArgumentException) { }
        var result = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;
            if (Rune.IsWhiteSpace(rune))
            {
                space = result.Length != 0;
                continue;
            }
            if (space) result.Append(' ');
            space = false;
            result.Append(rune.Value == 'ς' ? "σ" : Rune.ToLowerInvariant(rune).ToString());
        }
        return result.ToString();
    }
}
