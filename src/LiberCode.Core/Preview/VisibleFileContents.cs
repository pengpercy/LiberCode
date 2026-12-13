using System.Text;

namespace LiberCode.Core.Preview;

public readonly record struct FileWordRange(int Start, int End);

/// <summary>Literal matches in one preview line. Offsets are UTF-16, start inclusive and end exclusive.</summary>
public static class VisibleFileContents
{
    public const int MaximumWordLength = 128;
    public const int MaximumRanges = 64;

    public static IReadOnlyList<FileWordRange> FindWholeWords(string line, string word, out bool truncated)
    {
        truncated = false;
        if (string.IsNullOrWhiteSpace(word) || word.Length > MaximumWordLength) return [];
        List<FileWordRange>? ranges = null;
        var offset = 0;
        while (offset <= line.Length - word.Length)
        {
            var next = line.IndexOf(word, offset, StringComparison.OrdinalIgnoreCase);
            if (next < 0) break;
            var end = next + word.Length;
            offset = next + 1;
            Rune.DecodeLastFromUtf16(line.AsSpan(0, next), out var previous, out _);
            Rune.DecodeFromUtf16(line.AsSpan(end), out var following, out _);
            if (InWord(previous) || InWord(following)) continue;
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

    private static bool InWord(Rune rune) => rune.Value == '_' || Rune.IsLetterOrDigit(rune) ||
        Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark or
            System.Globalization.UnicodeCategory.SpacingCombiningMark;
}
