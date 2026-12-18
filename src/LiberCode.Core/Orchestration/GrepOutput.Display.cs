using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static partial class GrepOutput
{
    private const int DisplayTextLimit = 4096;
    private const int DisplayPatternLimit = 128;
    private const int DisplayLineLimit = 512;
    private const int DisplayRows = 64;
    private const int DisplayGroups = 32;
    private const int DisplayMarks = 128;

    public static ToolSearchDisplay? ProjectDisplay(string? output, string? root, string? pattern, string? plain)
    {
        if (output is not { Length: > 0 and <= DisplayTextLimit } ||
            plain is not { Length: > 0 and <= DisplayTextLimit } ||
            pattern is not { Length: > 0 and <= DisplayPatternLimit } || pattern.Any(char.IsControl) ||
            Parse(output, root ?? ".") is not { Count: > 0 and <= DisplayRows } matches ||
            matches.Any(match => match.Line is null || !IsDisplayPreview(match.Preview))) return null;
        try
        {
            var regex = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
                TimeSpan.FromMilliseconds(20));
            var groups = new List<ToolSearchDisplayGroup>();
            var marks = 0;
            foreach (var group in matches.GroupBy(match => match.FileName, StringComparer.Ordinal))
            {
                if (groups.Count >= DisplayGroups) return null;
                var rows = new List<ToolSearchDisplayLine>();
                foreach (var match in group)
                {
                    var line = match.Preview!;
                    var spans = new List<ToolSearchMark>();
                    foreach (var hit in regex.EnumerateMatches(line.AsSpan()))
                    {
                        if (hit.Length == 0) continue;
                        if (++marks > DisplayMarks || !IsUtf16Boundary(line, hit.Index) ||
                            !IsUtf16Boundary(line, hit.Index + hit.Length)) return null;
                        spans.Add(new(hit.Index, hit.Length));
                    }
                    rows.Add(new(match.Line!.Value, line, spans.ToArray()));
                }
                groups.Add(new(group.Key, rows.ToArray()));
            }
            var projection = new ToolSearchDisplay(groups.ToArray());
            return ValidateDisplay(projection, plain) ? projection : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
        {
            // Syntax/dialect or resource failures leave the ordinary inert
            // output intact. Never run another provider or subprocess.
            return null;
        }
    }

    public static bool ValidateDisplay(ToolSearchDisplay? display, string? plain)
    {
        if (plain is not { Length: > 0 and <= DisplayTextLimit } ||
            display?.Groups is not { Count: > 0 and <= DisplayGroups } groups) return false;
        var text = new StringBuilder();
        var labels = new HashSet<string>(StringComparer.Ordinal);
        int rowCount = 0, markCount = 0;
        foreach (var group in groups)
        {
            if (group is not
                    { Label: { Length: > 0 and <= DisplayLineLimit } name, Lines: { Count: > 0 and <= DisplayRows } rows } ||
                !IsDisplayLabel(name) || !labels.Add(name) || rowCount > DisplayRows - rows.Count) return false;
            rowCount += rows.Count;
            if (text.Length != 0) text.Append('\n');
            text.Append(name).Append('\n');
            foreach (var row in rows)
            {
                if (row is not { Number: > 0 } || !IsDisplayPreview(row.Preview) ||
                    row.Marks is not { Count: <= DisplayMarks } spans || markCount > DisplayMarks - spans.Count) return false;
                markCount += spans.Count;
                var end = 0;
                foreach (var span in spans)
                {
                    if (span is null || span.Offset < end || span.Offset >= row.Preview.Length ||
                        span.Length <= 0 || span.Length > row.Preview.Length - span.Offset ||
                        !IsUtf16Boundary(row.Preview, span.Offset) ||
                        !IsUtf16Boundary(row.Preview, span.Offset + span.Length)) return false;
                    end = span.Offset + span.Length;
                }
                text.Append("  ").Append(row.Number.ToString(CultureInfo.InvariantCulture)).Append(": ")
                    .Append(row.Preview).Append('\n');
                if (text.Length > DisplayTextLimit + 1) return false;
            }
        }
        return markCount > 0 && text.Length > 0 && text.ToString(0, text.Length - 1)
            .Equals(plain, StringComparison.Ordinal);
    }

    private static bool IsDisplayPreview(string? text) => text is { Length: > 0 and <= DisplayLineLimit } &&
        !text.Any(c => (char.IsControl(c) && c != '\t') || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');

    private static bool IsUtf16Boundary(string text, int offset) => offset <= 0 || offset >= text.Length ||
        !char.IsSurrogatePair(text[offset - 1], text[offset]);
}
