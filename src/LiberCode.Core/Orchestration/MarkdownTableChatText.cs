using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Monospaced, plain-text Markdown table for pasting into a chat.</summary>
public static class MarkdownTableChatText
{
    public static string Serialize(IEnumerable<IEnumerable<string>> rows, IReadOnlyList<string> separators)
    {
        var entries = rows.Select(row => row.Select(cell =>
        {
            var value = MarkdownTableCsv.NormalizeVisibleCell(cell);
            return (Value: value, Width: DisplayWidth(value));
        }).ToArray()).Where(row => row.Length != 0).ToArray();
        if (entries.Length == 0) return "";

        var columns = entries.Max(row => row.Length);
        var widths = Enumerable.Repeat(1, columns).ToArray();
        foreach (var row in entries)
            for (var i = 0; i < row.Length; i++) widths[i] = Math.Max(widths[i], row[i].Width);

        var aligned = new StringBuilder();
        for (var r = 0; r < entries.Length; r++)
        {
            if (r != 0) aligned.Append('\n');
            var line = new StringBuilder();
            for (var c = 0; c < columns; c++)
            {
                if (c != 0) line.Append("  ");
                var (value, width) = c < entries[r].Length ? entries[r][c] : ("", 0);
                var gap = widths[c] - width;
                var separator = c < separators.Count ? separators[c] : "";
                var left = separator.EndsWith(':') ? (separator.StartsWith(':') ? gap / 2 : gap) : 0;
                line.Append(' ', left).Append(value).Append(' ', gap - left);
            }
            aligned.Append(line.ToString().TrimEnd(' '));
            if (r == 0)
                aligned.Append('\n').AppendJoin("  ", widths.Select(width => new string('-', width)));
        }

        var longestRun = 0;
        var run = 0;
        foreach (var ch in aligned.ToString())
        {
            run = ch == '`' ? run + 1 : 0;
            longestRun = Math.Max(longestRun, run);
        }
        var fence = new string('`', Math.Max(3, longestRun + 1));
        return $"{fence}\n{aligned}\n{fence}";
    }

    private static int DisplayWidth(string text)
    {
        var segments = StringInfo.GetTextElementEnumerator(text);
        var width = 0;
        while (segments.MoveNext())
        {
            var wide = false;
            foreach (var rune in segments.GetTextElement().EnumerateRunes())
                if (IsWide(rune.Value)) { wide = true; break; }
            width += wide ? 2 : 1;
        }
        return width;
    }

    // Same width categories as the reference: CJK ranges, emoji presentation,
    // regional indicators, VS16 and keycaps. Evaluated once per grapheme,
    // so joined emoji, flags and combining marks don't add extra columns.
    private static bool IsWide(int value) => value is
        >= 0x1100 and <= 0x115f or 0x20e3 or >= 0x231a and <= 0x231b or
        >= 0x23e9 and <= 0x23ec or 0x23f0 or 0x23f3 or
        >= 0x25fd and <= 0x25fe or >= 0x2614 and <= 0x2615 or >= 0x2648 and <= 0x2653 or
        0x267f or 0x2693 or 0x26a1 or
        >= 0x26aa and <= 0x26ab or >= 0x26bd and <= 0x26be or >= 0x26c4 and <= 0x26c5 or
        0x26ce or 0x26d4 or 0x26ea or
        >= 0x26f2 and <= 0x26f3 or 0x26f5 or 0x26fa or
        0x26fd or 0x2705 or >= 0x270a and <= 0x270b or
        0x2728 or 0x274c or 0x274e or
        >= 0x2753 and <= 0x2755 or 0x2757 or >= 0x2795 and <= 0x2797 or
        0x27b0 or 0x27bf or >= 0x2b1b and <= 0x2b1c or
        0x2b50 or 0x2b55 or >= 0x2e80 and <= 0x3029 or
        >= 0x302e and <= 0x3098 or >= 0x309b and <= 0xa4cf or >= 0xac00 and <= 0xd7a3 or
        >= 0xf900 and <= 0xfaff or 0xfe0f or >= 0xfe30 and <= 0xfe4f or
        >= 0xff00 and <= 0xff60 or >= 0xffe0 and <= 0xffe6 or >= 0x16fe0 and <= 0x16fe3 or
        >= 0x16ff0 and <= 0x191d2 or >= 0x1aff0 and <= 0x1b2fb or 0x1f004 or
        0x1f0cf or 0x1f18e or >= 0x1f191 and <= 0x1f19a or
        >= 0x1f1e6 and <= 0x1f1ff or 0x1f201 or 0x1f21a or
        0x1f22f or >= 0x1f232 and <= 0x1f236 or >= 0x1f238 and <= 0x1f23a or
        >= 0x1f250 and <= 0x1f251 or >= 0x1f300 and <= 0x1f320 or >= 0x1f32d and <= 0x1f335 or
        >= 0x1f337 and <= 0x1f37c or >= 0x1f37e and <= 0x1f393 or >= 0x1f3a0 and <= 0x1f3ca or
        >= 0x1f3cf and <= 0x1f3d3 or >= 0x1f3e0 and <= 0x1f3f0 or 0x1f3f4 or
        >= 0x1f3f8 and <= 0x1f43e or 0x1f440 or >= 0x1f442 and <= 0x1f4fc or
        >= 0x1f4ff and <= 0x1f53d or >= 0x1f54b and <= 0x1f54e or >= 0x1f550 and <= 0x1f567 or
        0x1f57a or >= 0x1f595 and <= 0x1f596 or 0x1f5a4 or
        >= 0x1f5fb and <= 0x1f64f or >= 0x1f680 and <= 0x1f6c5 or 0x1f6cc or
        >= 0x1f6d0 and <= 0x1f6d2 or >= 0x1f6d5 and <= 0x1f6d8 or >= 0x1f6dc and <= 0x1f6df or
        >= 0x1f6eb and <= 0x1f6ec or >= 0x1f6f4 and <= 0x1f6fc or >= 0x1f7e0 and <= 0x1f7eb or
        0x1f7f0 or >= 0x1f90c and <= 0x1f93a or >= 0x1f93c and <= 0x1f945 or
        >= 0x1f947 and <= 0x1f9ff or >= 0x1fa70 and <= 0x1fa7c or >= 0x1fa80 and <= 0x1fa8a or
        >= 0x1fa8e and <= 0x1fac6 or 0x1fac8 or >= 0x1facd and <= 0x1fadc or
        >= 0x1fadf and <= 0x1faea or >= 0x1faef and <= 0x1faf8 or >= 0x20000 and <= 0x2fffd or
        >= 0x30000 and <= 0x3fffd;
}
