using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Matches only already-known display descriptors. No provider, registry or filesystem access.</summary>
public static class ComposerInlineSkills
{
    public sealed record Match<T>(int Start, int End, T Skill, string RawText) where T : class;
    private const int MaximumPreviewCharacters = 32_768;

    public static IEnumerable<Match<T>> Find<T>(string text, IReadOnlyList<T> skills, Func<T, string> getName) where T : class
    {
        if (text.Length == 0 || skills.Count == 0) yield break;
        var byName = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var skill in skills) byName.TryAdd(getName(skill), skill);

        for (var start = 0; start < text.Length; start++)
        {
            if (start > 0 && !IsWhitespace(text[start - 1]) ||
                !Rune.TryGetRuneAt(text, start, out var prefix) || Rune.GetUnicodeCategory(prefix) != UnicodeCategory.CurrencySymbol)
                continue;
            var nameStart = start + prefix.Utf16SequenceLength;
            if (nameStart == text.Length || !char.IsAsciiLetterOrDigit(text[nameStart])) continue;
            var end = nameStart + 1;
            while (end < text.Length && IsNameCharacter(text[end])) end++;
            var token = text.AsSpan(nameStart, end - nameStart);
            if ((end == text.Length || IsWhitespace(text[end])) &&
                (token.IndexOfAnyInRange('a', 'z') >= 0 || token.IndexOfAnyInRange('A', 'Z') >= 0))
            {
                var name = text[nameStart..end];
                if (!ComposerInlineTokens.IsMoney(name) && byName.TryGetValue(name, out var skill))
                    yield return new(start, end, skill, "$" + name);
            }
            start = end - 1;
        }
    }

    public static bool IsSuggestibleName(string name) =>
        name.Length > 0 && char.IsAsciiLetterOrDigit(name[0]) && name.Any(char.IsAsciiLetter) &&
        name.All(IsNameCharacter) && !ComposerInlineTokens.IsMoney(name);

    public static string DisplayName(string name, string? label) =>
        ComposerContextPresentation.SanitizeLabel(label?.Trim() ?? "", name);

    public static string ProjectPreview<T>(string text, IReadOnlyList<T> skills, Func<T, string> getName,
        Func<T, string?> getLabel) where T : class
    {
        if (text.Length > MaximumPreviewCharacters || skills.Count == 0) return text;
        var matches = Find(text, skills, getName).ToArray();
        if (matches.Length == 0) return text;

        // Unlike a rendered Markdown text node, a raw draft may contain literal
        // fences and inline source. Do not relabel tokens inside those spans.
        using var protections = ProtectedRanges(text).GetEnumerator();
        var hasProtection = protections.MoveNext();
        var output = new StringBuilder(text.Length);
        var cursor = 0;
        foreach (var match in matches)
        {
            while (hasProtection && protections.Current.End <= match.Start)
                hasProtection = protections.MoveNext();
            if (hasProtection && protections.Current.Start < match.End) continue;
            output.Append(text, cursor, match.Start - cursor)
                .Append(DisplayName(getName(match.Skill), getLabel(match.Skill)));
            cursor = match.End;
        }
        return cursor == 0 ? text : output.Append(text, cursor, text.Length - cursor).ToString();
    }

    private static IEnumerable<(int Start, int End)> ProtectedRanges(string text)
    {
        (TranscriptMarkdown.CodeFence Marker, int Depth)? fence = null;
        for (var i = 0; i < text.Length;)
        {
            if (i == 0 || text[i - 1] is '\r' or '\n')
            {
                var relativeNewline = text.AsSpan(i).IndexOfAny('\r', '\n');
                var lineEnd = relativeNewline < 0 ? text.Length : i + relativeNewline;
                var line = text.AsSpan(i, lineEnd - i);
                // Keep original UTF-16 offsets, but skip the entire CRLF
                // separator before checking the next quote continuation.
                var nextLine = lineEnd < text.Length - 1 && text[lineEnd] == '\r' &&
                    text[lineEnd + 1] == '\n' ? lineEnd + 2 : lineEnd + 1;
                if (fence is { } open)
                {
                    var fencedLine = line;
                    if (TranscriptMarkdown.ReadQuotePrefixes(ref fencedLine, open.Depth) == open.Depth)
                    {
                        if (TranscriptMarkdown.IsClosingFence(fencedLine, open.Marker)) fence = null;
                        yield return (i, lineEnd);
                        i = nextLine;
                        continue;
                    }
                    // A shallower line may be an ordinary token or start a
                    // new outer fence. Give it back to the regular scanner.
                    fence = null;
                }
                if (TranscriptMarkdown.ReadFenceBlockStart(line, out var depth) is { } first)
                {
                    fence = (first, depth);
                    yield return (i, lineEnd);
                    i = nextLine;
                    continue;
                }
            }
            if (text[i] == '`' && TranscriptMarkdown.TryReadInlineCode(text, i, out _, out var end))
            {
                yield return (i, end);
                i = end;
                continue;
            }
            if (text[i] == '[' && TranscriptMarkdown.TryReadInlineLink(text, i, out var link))
            {
                yield return (i, link.End);
                i = link.End;
                continue;
            }
            i++;
        }
    }

    private static bool IsNameCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character is ':' or '_' or '-';
    private static bool IsWhitespace(char character) => character == '\ufeff' || character != '\u0085' && char.IsWhiteSpace(character);
}
