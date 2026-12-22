namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    // Deliberately only a plain, top-level multi-line equals-underlined
    // heading, where the preceding physical line is a block boundary.
    public static bool TryReadPlainEqualsHeading(string[] lines, int start, out string text, out int next)
    {
        text = "";
        next = start;
        if ((uint)start >= (uint)lines.Length ||
            start > 0 && !string.IsNullOrWhiteSpace(lines[start - 1])) return false;
        const int maximumTitleLines = 8;
        for (var row = start; row < lines.Length && row - start <= maximumTitleLines; row++)
        {
            var line = lines[row];
            var rule = line.AsSpan().TrimEnd();
            if (rule.Length is >= 3 and <= 32 && rule.IndexOfAnyExcept('=') < 0)
            {
                if (row - start < 2) return false;
                text = string.Join("\n", lines, start, row - start);
                next = row + 1;
                return true;
            }
            if (!IsPlainHeadingLine(line)) return false;
        }
        return false;
    }

    private static bool IsPlainHeadingLine(string line)
    {
        if (line.Length is 0 or > 256 || !char.IsLetterOrDigit(line[0]) ||
            char.IsWhiteSpace(line[^1])) return false;
        foreach (var ch in line)
            if (!char.IsLetterOrDigit(ch) && ch is not (' ' or ',' or '.' or ':' or '!' or '?')) return false;
        return true;
    }
}
