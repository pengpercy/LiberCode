using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

public sealed record ThreadFindHit(string TurnId, bool IsUser, int Occurrence, int Offset, int? ProgressIndex = null);

public static class ThreadFind
{
    private static readonly Regex MarkdownLink = new(@"!?\[([^\]]*)\]\([^\r\n)]*\)", RegexOptions.CultureInvariant);
    private static readonly Regex MarkdownScaffold = new(@"(?m)^[ \t]*(?:`{3,}[^\r\n]*|#{1,6}\s+|[-*+]\s+|\d+[.)]\s+)", RegexOptions.CultureInvariant);

    // Use visible Markdown text for counting. Link destinations and fence names never appear in the transcript.
    public static string VisibleMarkdown(string source) =>
        MarkdownScaffold.Replace(MarkdownLink.Replace(source, "$1"), "").Replace("**", "").Replace("`", "");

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
