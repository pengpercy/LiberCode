using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

public sealed record ThreadFindHit(string TurnId, bool IsUser, int Occurrence, int Offset, int? ProgressIndex = null);

public static class ThreadFind
{
    private static readonly Regex MarkdownPrefix = new(@"^[ \t]*(?:#{1,6} +|[-*+] |\d+[.)] )", RegexOptions.CultureInvariant);

    // Code is already display text. In particular, SQL backticks, shell
    // emphasis-like operators and link-shaped strings must survive projection.
    public static string VisibleMarkdown(string source)
    {
        if (string.IsNullOrEmpty(source)) return "";
        var text = new StringBuilder(source.Length);
        var inCode = false;
        foreach (var line in source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }
            if (text.Length > 0) text.Append('\n');
            if (inCode) text.Append(line);
            else AppendVisibleInline(text, MarkdownPrefix.Replace(line.Trim(), ""));
        }
        return text.ToString();
    }

    private static void AppendVisibleInline(StringBuilder text, string line)
    {
        for (var i = 0; i < line.Length;)
        {
            // Match the order used by the timeline renderer: never parse
            // nested Markdown inside displayed code, bold, or a link label.
            if (line[i] == '`' && line.IndexOf('`', i + 1) is var codeEnd && codeEnd > i)
            {
                text.Append(line, i + 1, codeEnd - i - 1);
                i = codeEnd + 1;
            }
            else if (line.AsSpan(i).StartsWith("**", StringComparison.Ordinal) &&
                     line.IndexOf("**", i + 2, StringComparison.Ordinal) is var boldEnd && boldEnd > i + 2)
            {
                text.Append(line, i + 2, boldEnd - i - 2);
                i = boldEnd + 2;
            }
            else if (line[i] == '[' && line.IndexOf("](", i + 1, StringComparison.Ordinal) is var labelEnd && labelEnd > i &&
                     line.IndexOf(')', labelEnd + 2) is var linkEnd && linkEnd > labelEnd)
            {
                text.Append(line, i + 1, labelEnd - i - 1);
                i = linkEnd + 1;
            }
            else
            {
                text.Append(line[i++]);
            }
        }
    }

    public static IEnumerable<int> Occurrences(string text, string query)
    {
        if (query.Length == 0 || text.Length < query.Length) yield break;
        var haystack = Fold(text);
        var needle = Fold(query);
        for (var position = 0; position <= haystack.Length - needle.Length;)
        {
            var index = haystack.IndexOf(needle, position, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            yield return index;
            position = index + needle.Length;
        }
    }

    private static string Fold(string text) => text.Replace('’', '\'').Replace('‘', '\'').Replace('ς', 'σ');
}
