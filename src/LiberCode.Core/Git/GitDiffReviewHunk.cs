using System.Globalization;

namespace LiberCode.Core.Git;

/// <summary>Original contiguous patch row interval, emitted only for a complete validated hunk.</summary>
public sealed record GitDiffReviewHunk(int FirstRow, int RowCount)
{
    internal static bool TryReadHeader(string header, out int oldCount, out int newCount)
    {
        oldCount = newCount = 0;
        if (!header.StartsWith("@@ ", StringComparison.Ordinal)) return false;
        var body = header.AsSpan(3);
        var firstSpace = body.IndexOf(' ');
        if (firstSpace < 0) return false;
        var rest = body[(firstSpace + 1)..];
        var secondSpace = rest.IndexOf(' ');
        return secondSpace >= 0 &&
            (rest[(secondSpace + 1)..].SequenceEqual("@@") ||
                rest[(secondSpace + 1)..].StartsWith("@@ ", StringComparison.Ordinal)) &&
            ReadRange(body[..firstSpace], '-', out oldCount) &&
            ReadRange(rest[..secondSpace], '+', out newCount);

        static bool ReadRange(ReadOnlySpan<char> text, char sign, out int count)
        {
            count = 1;
            if (text.Length < 2 || text[0] != sign) return false;
            text = text[1..];
            var comma = text.IndexOf(',');
            var startText = comma < 0 ? text : text[..comma];
            if (!int.TryParse(startText, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ||
                comma >= 0 && !int.TryParse(text[(comma + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out count))
                return false;
            return (count == 0 || start > 0) && (long)start + count <= int.MaxValue;
        }
    }
}
