using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Preview;

public readonly record struct FileWordRange(int Start, int End);

/// <summary>Literal matches in one preview line. Offsets are UTF-16, start inclusive and end exclusive.</summary>
public static class VisibleFileContents
{
    public const int MaximumWordLength = 128;
    public const int MaximumRanges = 64;

    public static IReadOnlyList<FileWordRange> FindWholeWords(string line, string word, out bool truncated) =>
        FindLiteral(line, word, wholeWord: true, matchCase: false, out truncated);

    public static IReadOnlyList<FileWordRange> FindLiteral(
        string line, string word, bool wholeWord, bool matchCase, out bool truncated)
    {
        truncated = false;
        if (string.IsNullOrWhiteSpace(word) || word.Length > MaximumWordLength) return [];
        List<FileWordRange>? ranges = null;
        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var offset = 0;
        while (offset <= line.Length - word.Length)
        {
            var next = line.IndexOf(word, offset, comparison);
            if (next < 0) break;
            var end = next + word.Length;
            offset = next + 1;
            if (wholeWord && !HasWordBoundaries(line, next, end)) continue;
            if (ranges?.Count == MaximumRanges)
            {
                truncated = true;
                break;
            }
            (ranges ??= []).Add(new(next, end));
            offset = end;
        }
        return ranges ?? [];
    }

    internal static bool HasWordBoundaries(string line, int start, int end)
    {
        Rune.DecodeLastFromUtf16(line.AsSpan(0, start), out var previous, out _);
        Rune.DecodeFromUtf16(line.AsSpan(end), out var following, out _);
        return !InWord(previous) && !InWord(following);
    }

    private static bool InWord(Rune rune) => rune.Value == '_' || Rune.IsLetterOrDigit(rune) ||
        Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark or
            System.Globalization.UnicodeCategory.SpacingCombiningMark;
}

/// <summary>Built once per explicit search, off the UI thread. Only syntax errors fall back to literal text.</summary>
public sealed class VisibleFilePattern
{
    private readonly string _query;
    private readonly Regex? _regex;

    private readonly bool _wholeWord;
    private readonly bool _matchCase;

    public VisibleFilePattern(string query, bool wholeWord = false, bool matchCase = false)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > VisibleFileContents.MaximumWordLength ||
            query.Any(char.IsControl)) throw new ArgumentException("Invalid visible file query.", nameof(query));
        _query = query;
        _wholeWord = wholeWord;
        _matchCase = matchCase;
        try
        {
            var options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
            if (!matchCase) options |= RegexOptions.IgnoreCase;
            _regex = new Regex(query, options, TimeSpan.FromMilliseconds(100));
        }
        catch (RegexParseException) { _regex = null; }
    }

    public bool IsLiteralFallback => _regex is null;

    public IReadOnlyList<FileWordRange> Find(string line, out bool truncated, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (_regex is null) return VisibleFileContents.FindLiteral(line, _query, _wholeWord, _matchCase, out truncated);

        truncated = false;
        List<FileWordRange>? ranges = null;
        foreach (var match in _regex.EnumerateMatches(line.AsSpan()))
        {
            token.ThrowIfCancellationRequested();
            if (match.Length == 0) continue; // No source span to open. EnumerateMatches advances past empty matches.
            if (_wholeWord && !VisibleFileContents.HasWordBoundaries(line, match.Index, match.Index + match.Length)) continue;
            if (ranges?.Count == VisibleFileContents.MaximumRanges)
            {
                truncated = true;
                break;
            }
            (ranges ??= []).Add(new(match.Index, match.Index + match.Length));
        }
        return ranges ?? [];
    }
}
