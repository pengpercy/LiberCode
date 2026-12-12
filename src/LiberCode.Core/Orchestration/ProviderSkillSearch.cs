using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

public readonly record struct ProviderSkillSearchFields(string Name, string Label, string? ShortDescription = null,
    string? Description = null, string? Scope = null);

/// <summary>Ranks already supplied skill descriptions without looking up or executing a skill.</summary>
public static class ProviderSkillSearch
{
    public static IReadOnlyList<T> Rank<T>(IEnumerable<T> candidates, Func<T, ProviderSkillSearchFields> fields,
        string query, int limit = int.MaxValue)
    {
        if (limit <= 0) return [];
        var normalized = query.Trim();
        var offset = 0;
        while (offset < normalized.Length && Rune.TryGetRuneAt(normalized, offset, out var prefix) &&
            Rune.GetUnicodeCategory(prefix) == UnicodeCategory.CurrencySymbol)
            offset += prefix.Utf16SequenceLength;
        normalized = normalized[offset..].ToLowerInvariant();
        var entries = candidates.Select(item => (Item: item, Fields: fields(item)))
            .DistinctBy(entry => entry.Fields.Name, StringComparer.Ordinal);
        if (normalized.Length == 0) return entries.Take(limit).Select(entry => entry.Item).ToArray();

        return entries.Select(entry => (entry.Item, entry.Fields, Score: Score(entry.Fields, normalized)))
            .Where(entry => entry.Score != int.MaxValue)
            .OrderBy(entry => entry.Score)
            .ThenBy(entry => entry.Fields.Label.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(entry => entry.Fields.Name, StringComparer.Ordinal)
            .Take(limit).Select(entry => entry.Item).ToArray();
    }

    internal static int Score(ProviderSkillSearchFields fields, string query)
    {
        var score = Match(fields.Name, 0, 2, 4, 6, 100, "-_/");
        score = Math.Min(score, Match(fields.Label, 1, 3, 5, 7, 110));
        score = Math.Min(score, Match(fields.ShortDescription, 20, 22, 24, 26));
        score = Math.Min(score, Match(fields.Description, 30, 32, 34, 36));
        return Math.Min(score, Match(fields.Scope, 40, 42, null, 44));

        int Match(string? value, int exact, int prefix, int? boundary, int contains, int? fuzzy = null,
            string markers = " -_/") => ComposerSlashCommands.ScoreText(value?.ToLowerInvariant() ?? "", query,
                exact, prefix, boundary ?? contains, contains, fuzzy, boundary.HasValue ? markers : "") ?? int.MaxValue;
    }
}
