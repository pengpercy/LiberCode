using System.Globalization;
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
        string line, string word, bool wholeWord, bool matchCase, out bool truncated) =>
        FindLiteralRanges(line, word, matchCase, wholeWord ? HasWordBoundaries : null, out truncated);

    internal static IReadOnlyList<FileWordRange> FindLiteralRanges(string line, string word, bool matchCase,
        Func<string, int, int, bool>? acceptsRange, out bool truncated)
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
            if (acceptsRange is not null && !acceptsRange(line, next, end)) continue;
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

    private static bool HasWordBoundaries(string line, int start, int end)
    {
        Rune.DecodeLastFromUtf16(line.AsSpan(0, start), out var previous, out _);
        Rune.DecodeFromUtf16(line.AsSpan(end), out var following, out _);
        return !InWord(previous) && !InWord(following);
    }

    private static bool InWord(Rune rune) => rune.Value == '_' || Rune.IsLetterOrDigit(rune) ||
        Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark;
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
        if (_regex is null)
            return VisibleFileContents.FindLiteralRanges(line, _query, _matchCase,
                _wholeWord ? HasRegexWordBoundaries : null, out truncated);

        truncated = false;
        List<FileWordRange>? ranges = null;
        foreach (var match in _regex.EnumerateMatches(line.AsSpan()))
        {
            token.ThrowIfCancellationRequested();
            if (match.Length == 0) continue; // No source span to open. EnumerateMatches advances past empty matches.
            if (_wholeWord && !HasRegexWordBoundaries(line, match.Index, match.Index + match.Length)) continue;
            if (ranges?.Count == VisibleFileContents.MaximumRanges)
            {
                truncated = true;
                break;
            }
            (ranges ??= []).Add(new(match.Index, match.Index + match.Length));
        }
        return ranges ?? [];
    }

    // T3 checks each edge of the actual regex span (including syntax fallback).
    // Keep punctuation inside the match: e.g. foo\( in foo(bar) ends at a boundary.
    private static bool HasRegexWordBoundaries(string line, int start, int end) =>
        IsBoundary(line, start) && IsBoundary(line, end);

    private static bool IsBoundary(string line, int index)
    {
        if (index == 0 || index == line.Length) return true;
        // .NET regex offsets are UTF-16. Never promote half a scalar to a word.
        if (char.IsSurrogatePair(line, index - 1)) return false;
        Rune.DecodeLastFromUtf16(line.AsSpan(0, index), out var left, out _);
        Rune.DecodeFromUtf16(line.AsSpan(index), out var right, out _);
        return !IsWord(left) || !IsWord(right);

        static bool IsWord(Rune rune) => rune.Value == '_' || Rune.IsLetter(rune) || Rune.IsNumber(rune) ||
            Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
                UnicodeCategory.EnclosingMark;
    }
}
