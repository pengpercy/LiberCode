using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Composer;

public sealed record LocalDictationWord(string Term, string[] Aliases);

public static class LocalDictationVocabulary
{
    public const string SettingKey = "voice:custom-words";
    public const int MaxTerms = 32;
    public const int MaxAliases = 8;
    public const int MaxLiteral = 100;
    private const int TranscriptLimit = 64 * 1024;

    public static string? Literal(string? value)
    {
        if (value is null || value.Length > MaxLiteral) return null;
        value = value.Trim();
        if (value.Length == 0) return null;
        var rest = value.AsSpan();
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out var rune, out var width) != OperationStatus.Done ||
                Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) return null;
            rest = rest[width..];
        }
        return value;
    }

    public static LocalDictationWord[]? Read(string? raw)
    {
        if (raw is null) return [];
        if (raw.Length > 192 * 1024) return null;
        try
        {
            var words = JsonSerializer.Deserialize(raw, LocalDictationVocabularyJson.Default.LocalDictationWordArray);
            return words is not null && IsValid(words) ? words : null;
        }
        catch (JsonException) { return null; }
    }

    public static string Write(LocalDictationWord[] words) =>
        JsonSerializer.Serialize(words, LocalDictationVocabularyJson.Default.LocalDictationWordArray);

    private static bool IsValid(IReadOnlyList<LocalDictationWord> words)
    {
        if (words.Count > MaxTerms) return false;
        var literals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in words)
            if (word?.Term is not { } term || Literal(term) != term || !literals.Add(term))
                return false;
        foreach (var word in words)
        {
            if (word.Aliases is null || word.Aliases.Length > MaxAliases) return false;
            foreach (var alias in word.Aliases)
                if (alias is null || Literal(alias) != alias || !literals.Add(alias)) return false;
        }
        return true;
    }

    public static string Apply(string transcript, IReadOnlyList<LocalDictationWord> words)
    {
        if (transcript.Length is 0 or > TranscriptLimit || words.Count == 0 || !IsValid(words)) return transcript;
        var byFirst = words.SelectMany(word => word.Aliases.Select(alias => (Alias: alias, word.Term)))
            .OrderByDescending(pair => pair.Alias.Length).ToLookup(pair => pair.Alias[0]);
        StringBuilder? output = null;
        var cursor = 0;
        for (var i = 0; i < transcript.Length;)
        {
            if (i == 0 || !WordRune(transcript.AsSpan(0, i), before: true))
                foreach (var (alias, term) in byFirst[transcript[i]])
                {
                    if (!transcript.AsSpan(i).StartsWith(alias, StringComparison.Ordinal)) continue;
                    var end = i + alias.Length;
                    if (end != transcript.Length && WordRune(transcript.AsSpan(end), before: false)) continue;
                    output ??= new StringBuilder(transcript.Length);
                    if (output.Length + i - cursor + term.Length > TranscriptLimit) return transcript;
                    output.Append(transcript, cursor, i - cursor).Append(term);
                    cursor = i = end;
                    goto Next;
                }
            i++;
        Next:;
        }
        if (output is null || output.Length + transcript.Length - cursor > TranscriptLimit) return transcript;
        return output.Append(transcript, cursor, transcript.Length - cursor).ToString();
    }

    private static bool WordRune(ReadOnlySpan<char> edge, bool before)
    {
        Rune rune;
        var status = before ? Rune.DecodeLastFromUtf16(edge, out rune, out _) : Rune.DecodeFromUtf16(edge, out rune, out _);
        return status != OperationStatus.Done || Rune.IsLetterOrDigit(rune) ||
            Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
                UnicodeCategory.EnclosingMark or UnicodeCategory.ConnectorPunctuation;
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, MaxDepth = 5)]
[JsonSerializable(typeof(LocalDictationWord[]))]
internal partial class LocalDictationVocabularyJson : JsonSerializerContext;
