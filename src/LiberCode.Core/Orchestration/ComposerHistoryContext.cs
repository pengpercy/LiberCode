using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

internal static partial class ComposerHistoryContext
{
    private const string Scheme = "t3-context://v1/";
    [GeneratedRegex(@"(?<image>!)?\[[^\[\]\\\r\n]{1,200}\]\(t3-context://v1/(?<kind>terminal|image)/[A-Za-z0-9_-]{1,128}\)",
        RegexOptions.CultureInvariant, 75)]
    private static partial Regex CanonicalChip();

    internal static string WithoutDetachedChips(string text)
    {
        if (text.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            !text.Contains(Scheme, StringComparison.Ordinal)) return text;

        var output = new StringBuilder(text.Length);
        var fence = '\0';
        var fenceWidth = 0;
        var inlineWidth = 0;
        try
        {
            for (var start = 0; start < text.Length;)
            {
                var raw = text.AsSpan(start);
                var length = raw.IndexOfAny('\r', '\n');
                if (length < 0) length = raw.Length;
                var span = raw[..length];
                var newline = length == raw.Length ? 0 :
                    raw[length] == '\r' && length + 1 < raw.Length && raw[length + 1] == '\n' ? 2 : 1;
                var literal = span.TrimStart(' ');
                var indent = span.Length - literal.Length;
                var run = 0;
                var ch = literal.IsEmpty ? '\0' : literal[0];
                if (indent < 4 && ch is ('`' or '~'))
                    while (run < literal.Length && literal[run] == ch) run++;

                // Quoted and indented blocks can hold nested examples.
                var inCode = fenceWidth != 0 || indent >= 2 || literal.StartsWith("\t", StringComparison.Ordinal) ||
                    literal.StartsWith(">", StringComparison.Ordinal);
                if (run >= 3)
                {
                    if (fenceWidth == 0)
                    {
                        fence = ch;
                        fenceWidth = run;
                        inlineWidth = 0;
                        inCode = true;
                    }
                    else if (ch == fence && run >= fenceWidth && literal[run..].Trim().IsEmpty)
                    {
                        fence = '\0';
                        fenceWidth = 0;
                    }
                }
                if (inCode)
                    output.Append(raw[..(length + newline)]);
                else
                {
                    var line = span.ToString();
                    var projected = CleanLine(line, ref inlineWidth);
                    if (line == projected || !string.IsNullOrWhiteSpace(projected))
                        output.Append(projected).Append(raw.Slice(length, newline));
                    else if (newline == 0 && output.Length > 0)
                        RemoveOneTrailingSeparator(output);
                }
                start += length + newline;
            }
        }
        catch (RegexMatchTimeoutException) { return text; }
        return output.ToString();
    }

    private static string CleanLine(string line, ref int codeRun)
    {
        StringBuilder? result = null;
        var from = 0;
        var scan = 0;
        if (line.Contains(Scheme, StringComparison.Ordinal))
        foreach (Match match in CanonicalChip().Matches(line))
        {
            AdvanceCodeRun(line, match.Index, ref scan, ref codeRun);
            if (codeRun != 0 || IsEscaped(line, match.Index) ||
                match.Groups["image"].Success != (match.Groups["kind"].Value == "image")) continue;
            result ??= new StringBuilder(line.Length);
            result.Append(line, from, match.Index - from);
            from = match.Index + match.Length;
            if (from < line.Length && line[from] == ' ' &&
                (result.Length == 0 || result[^1] == ' ')) from++;
            scan = from;
        }
        AdvanceCodeRun(line, line.Length, ref scan, ref codeRun);
        return result is null ? line : result.Append(line, from, line.Length - from).ToString();
    }

    private static void AdvanceCodeRun(string line, int end, ref int scan, ref int codeRun)
    {
        while (scan < end)
        {
            var tick = scan++;
            if (line[tick] != '`' || IsEscaped(line, tick)) continue;
            var width = 1;
            while (scan < end && line[scan] == '`') { width++; scan++; }
            if (codeRun == 0) codeRun = width;
            else if (codeRun == width) codeRun = 0;
        }
    }

    private static bool IsEscaped(string value, int index)
    {
        var slashes = 0;
        for (var i = index - 1; i >= 0 && value[i] == '\\'; i--) slashes++;
        return (slashes & 1) != 0;
    }

    private static void RemoveOneTrailingSeparator(StringBuilder text)
    {
        if (text[^1] == '\n')
        {
            text.Length--;
            if (text.Length > 0 && text[^1] == '\r') text.Length--;
        }
        else if (text[^1] == '\r') text.Length--;
    }
}
