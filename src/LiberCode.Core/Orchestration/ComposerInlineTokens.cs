using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Orchestration;

public enum ComposerInlineTokenKind { Mention, Skill }

public sealed record ComposerInlineToken(ComposerInlineTokenKind Kind, string Value, string Source, int Start, int End);

/// <summary>Draft display and suggestion grammar only. Never resolves/opens files, authorizes skills, or changes submitted text.</summary>
public static partial class ComposerInlineTokens
{
    private const int MaximumProjectionCharacters = 32_768;
    private const string Trailing = "*~.,!?;:)";

    public static IReadOnlyList<ComposerInlineToken> Collect(string text,
        IReadOnlyList<ComposerInlineToken>? preserveTrailingFrom = null) =>
        CollectCore(text, preserveTrailingFrom, linksOnly: false);

    /// <summary>Restores the delimiter lost when sending a trailing chip, only for recalled editor text.</summary>
    public static string RestoreTrailingTokenSpace(string text)
    {
        if (text.Length is 0 or >= MaximumProjectionCharacters || char.IsWhiteSpace(text[^1]) || EndsInToken(text))
            return text;
        var withDelimiter = text + " ";
        return EndsInToken(withDelimiter) ? withDelimiter : text;

        bool EndsInToken(string candidate)
        {
            foreach (var token in Collect(candidate))
            {
                if (token.End > text.Length) continue;
                var trailing = text.AsSpan(token.End);
                var end = 0;
                while (end < trailing.Length && Trailing.Contains(trailing[end])) end++;
                if (end == trailing.Length) return true;
            }
            return false;
        }
    }

    public static string FileLinksToPlainText(string text)
    {
        if (text.Length >= MaximumProjectionCharacters || !text.Contains('[')) return text;
        var tokens = CollectCore(text + " ", null, linksOnly: true);
        if (tokens.Count == 0) return text;
        var result = new System.Text.StringBuilder(text.Length);
        var cursor = 0;
        foreach (var token in tokens)
        {
            result.Append(text, cursor, token.Start - cursor).Append(Basename(token.Value));
            cursor = token.End;
        }
        return result.Append(text, cursor, text.Length - cursor).ToString();
    }

    public static bool IsMoney(string query)
    {
        if (query.Length is 0 or > 128) return false;
        var index = query[0] == '.' ? 1 : 0;
        if (index == query.Length || !char.IsAsciiDigit(query[index++])) return false;
        while (index < query.Length && (char.IsAsciiDigit(query[index]) || query[index] is ',' or '.' or '_')) index++;
        if (index < query.Length && "kKmMbBtT".Contains(query[index])) index++;
        else if (index < query.Length && query[index] is 'e' or 'E')
        {
            if (++index == query.Length || !char.IsAsciiDigit(query[index])) return false;
            do { index++; } while (index < query.Length && char.IsAsciiDigit(query[index]));
        }
        while (index < query.Length && ".,;:!?)".Contains(query[index])) index++;
        return index == query.Length;
    }

    private static bool IsNonFileReference(string candidate)
    {
        if (candidate.Length is 0 or > 512) return false;
        var slash = candidate.IndexOf('/');
        if (slash > 0 && PackagePart(candidate.AsSpan(0, slash)))
        {
            var rest = candidate.AsSpan(slash + 1);
            var next = rest.IndexOf('/');
            if (next < 0 ? PackagePart(rest) : PackagePart(rest[..next]) && ValidPackageTail(rest[(next + 1)..]))
                return true;
        }
        if (!Rune.TryGetRuneAt(candidate, 0, out var first) || !IsIdentifierStart(first)) return false;
        foreach (var rune in candidate.AsSpan(first.Utf16SequenceLength).EnumerateRunes())
        {
            if (rune.Value == '(') return true;
            if (rune.Value is '.' or '$' or '_' or 0x200c or 0x200d or 0x00b7 or 0x0387 or 0x19da or >= 0x1369 and <= 0x1371)
                continue;
            if (!IsIdentifierStart(rune) && Rune.GetUnicodeCategory(rune) is not (
                UnicodeCategory.DecimalDigitNumber or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or
                UnicodeCategory.ConnectorPunctuation)) return false;
        }
        return false;

        static bool PackagePart(ReadOnlySpan<char> value)
        {
            if (value.IsEmpty || !IsLowerLetterOrDigit(value[0])) return false;
            foreach (var character in value)
                if (!IsLowerLetterOrDigit(character) && character is not ('.' or '_' or '-')) return false;
            return true;
        }
        static bool ValidPackageTail(ReadOnlySpan<char> value)
        {
            if (value.IsEmpty) return false;
            foreach (var character in value)
                if (char.IsWhiteSpace(character) || character is '@' or '"') return false;
            return true;
        }
        static bool IsLowerLetterOrDigit(char value) => value is >= 'a' and <= 'z' || char.IsAsciiDigit(value);
        static bool IsIdentifierStart(Rune rune) => rune.Value is '_' or '$' ||
            Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.LetterNumber ||
            rune.Value is 0x1885 or 0x1886 or 0x2118 or 0x212e or 0x309b or 0x309c;
    }

    private static IReadOnlyList<ComposerInlineToken> CollectCore(string text,
        IReadOnlyList<ComposerInlineToken>? previous, bool linksOnly)
    {
        if (text.Length is 0 or > MaximumProjectionCharacters) return [];
        try
        {
            var matches = new List<ComposerInlineToken>();
            for (var cursor = 0; cursor < text.Length; cursor++)
            {
                if (text[cursor] != '[' || !AtLinkBoundary(text, cursor)) continue;
                if (!TryReadDisplayFileLink(text, cursor, out var label, out var encoded, out var finish) ||
                    !HasFileDelimiter(text, finish)) continue;
                var decoded = Uri.UnescapeDataString(encoded);
                if (decoded.Length == 0 || decoded.Any(char.IsControl) || MarkdownFileLinks.IsNetwork(decoded) ||
                    LooksLikeUriScheme(decoded) && !(decoded.Length >= 3 && decoded[2] is '/' or '\\' &&
                        char.IsAsciiLetter(decoded[0]) && decoded[1] == ':'))
                    continue;
                var path = ComposerFileLink.ReadEncodedPath(encoded, decoded);
                if (!string.Equals(label, Basename(path), StringComparison.Ordinal)) continue;
                Add(ComposerInlineTokenKind.Mention, path, cursor, finish);
                cursor = finish - 1;
            }

            if (!linksOnly)
            {
                foreach (var (start, stop, path) in ReadMentions(text))
                    Add(ComposerInlineTokenKind.Mention, path, start, stop);
                if (text.Any(character => char.GetUnicodeCategory(character) == UnicodeCategory.CurrencySymbol))
                    foreach (Match match in Skills().Matches(text))
                    {
                        var token = match.Groups[2].Value;
                        if (token.Length == 0 || !token.Any(char.IsAsciiLetter) || IsMoney(token)) continue;
                        Add(ComposerInlineTokenKind.Skill, token, match.Index + match.Groups[1].Length, match.Index + match.Length);
                    }

                foreach (var token in previous ?? [])
                    if (token.Start >= 0 && token.Start < token.End && token.End == text.Length &&
                        text.AsSpan(token.Start).SequenceEqual(token.Source))
                        matches.Add(token);

            }

            // Conservative single-line formulas and code stay literal. Mask
            // serialized filenames before looking for formula delimiters.
            if (matches.Count > 0 && (text.Contains('`') || text.Contains('$') ||
                text.Contains("\\(") || text.Contains("\\[")))
            {
                var masked = text.ToCharArray();
                foreach (var match in matches.Where(match => match.Kind == ComposerInlineTokenKind.Mention && match.Source[0] == '['))
                    masked.AsSpan(match.Start, match.End - match.Start).Fill('x');
                var literalRanges = ProtectedSpans().Matches(new string(masked)).Cast<Match>().ToArray();
                matches.RemoveAll(token => literalRanges.Any(range => token.Start < range.Index + range.Length && token.End > range.Index));
            }

            var resolved = new List<ComposerInlineToken>(matches.Count);
            using var fences = CodeFenceRanges(text).GetEnumerator();
            var insideFences = matches.Count > 0 && fences.MoveNext();
            var end = 0;
            foreach (var match in matches.OrderBy(match => match.Start).ThenByDescending(match => match.End))
            {
                if (match.Start < end) continue;
                while (insideFences && fences.Current.End <= match.Start) insideFences = fences.MoveNext();
                if (insideFences && fences.Current.Start < match.End) continue;
                resolved.Add(match);
                end = match.End;
            }
            return resolved;

            void Add(ComposerInlineTokenKind kind, string value, int start, int finish) =>
                matches.Add(new(kind, value, text[start..finish], start, finish));
        }
        catch (RegexMatchTimeoutException) { return []; }
    }

    // Keep literal source copied into draft previews, including while an
    // opening fence has yet to be closed. Offsets remain in the untouched draft.
    private static IEnumerable<(int Start, int End)> CodeFenceRanges(string text)
    {
        TranscriptMarkdown.CodeFence? opening = null;
        var start = 0;
        for (var offset = 0; offset < text.Length;)
        {
            var next = text.AsSpan(offset).IndexOfAny('\r', '\n');
            var end = next < 0 ? text.Length : offset + next;
            if (opening is { } fence)
            {
                if (TranscriptMarkdown.IsClosingFence(text.AsSpan(offset, end - offset), fence))
                {
                    yield return (start, end);
                    opening = null;
                }
            }
            else if (TranscriptMarkdown.ReadFence(text.AsSpan(offset, end - offset)) is { } opener)
            {
                start = offset;
                opening = opener;
            }

            offset = end == text.Length ? end :
                end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
        if (opening is not null) yield return (start, text.Length);
    }

    private static bool TryReadDisplayFileLink(string text, int start, out string label, out string destination, out int end)
    {
        label = destination = "";
        end = start;
        var boundary = start + Math.Min(1024, text.Length - start);
        var cursor = start + 1;
        var output = new StringBuilder();
        var labelUnits = 0;
        while (cursor < boundary && text[cursor] != ']')
        {
            if (++labelUnits > 512) return false;
            var character = text[cursor++];
            if (character == '\\')
            {
                if (cursor == boundary || text[cursor] is '\r' or '\n') return false;
                output.Append(text[cursor++]);
            }
            else if (character == '[') return false;
            else if (character == '&' && cursor + 4 <= boundary && text[cursor] == '#' && text[cursor + 1] == '9' &&
                text[cursor + 2] is '1' or '3' && text[cursor + 3] == ';')
            {
                output.Append(text[cursor + 2] == '1' ? '[' : ']');
                cursor += 4;
            }
            else output.Append(character);
        }
        if (cursor + 2 >= boundary || text[cursor + 1] != '(') return false;
        var hrefStart = cursor += 2;
        while (cursor < boundary && text[cursor] != ')' && !char.IsWhiteSpace(text[cursor])) cursor++;
        if (cursor == hrefStart || cursor == boundary || text[cursor] != ')') return false;
        label = output.ToString();
        destination = text[hrefStart..cursor];
        end = cursor + 1;
        return true;
    }

    private static bool LooksLikeUriScheme(string text)
    {
        if (!char.IsAsciiLetter(text[0])) return false;
        var cursor = 1;
        while (cursor < text.Length && (char.IsAsciiLetterOrDigit(text[cursor]) || text[cursor] is '+' or '.' or '-'))
            cursor++;
        return cursor < text.Length && text[cursor] == ':';
    }

    private static IEnumerable<(int Start, int End, string Path)> ReadMentions(string text)
    {
        int[]? nextQuote = null;
        for (var cursor = 0; cursor < text.Length; cursor++)
        {
            if (text[cursor] != '@' || cursor + 1 == text.Length ||
                cursor > 0 && !char.IsWhiteSpace(text[cursor - 1])) continue;
            var start = cursor;
            var quoted = text[start + 1] == '"';
            int end;
            string value;
            if (quoted)
            {
                // Find the closing quote in O(1), even when many malformed
                // candidates overlap. A failed quoted token must not swallow
                // a later independent valid mention.
                nextQuote ??= NextUnescapedQuotes(text);
                var close = nextQuote[start + 2];
                if (close < 0 || close + 1 == text.Length || !char.IsWhiteSpace(text[close + 1]))
                    continue;
                var output = new StringBuilder(close - start - 2);
                for (var at = start + 2; at < close; at++)
                {
                    var character = text[at];
                    if (character == '\\' && at + 1 < close)
                    {
                        var escaped = text[++at];
                        if (escaped is not ('"' or '\\')) output.Append(character);
                        output.Append(escaped);
                    }
                    else output.Append(character);
                }
                value = output.ToString();
                end = close + 1;
            }
            else
            {
                end = start + 1;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('@' or '"')) end++;
                value = TrimPunctuation(text[(start + 1)..end]);
            }
            // Skip only the recognized portion; progress is always forward, including malformed quotes.
            cursor = end - 1;
            if (end == text.Length || !char.IsWhiteSpace(text[end]) || value.Length == 0 ||
                value.Any(char.IsControl) || MarkdownFileLinks.IsNetwork(value) || !quoted && IsNonFileReference(value))
                continue;
            yield return (start, quoted ? end : start + 1 + value.Length, value);
        }
    }

    private static int[] NextUnescapedQuotes(string text)
    {
        var next = new int[text.Length + 1];
        var escaped = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"' && !escaped) next[i] = 1;
            escaped = text[i] == '\\' && !escaped;
        }
        var nearest = -1;
        next[^1] = nearest;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            if (next[i] == 1) nearest = i;
            next[i] = nearest;
        }
        return next;
    }

    private static string Basename(string path) => path[(Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1)..];

    private static bool AtLinkBoundary(string text, int offset)
    {
        while (offset > 0 && text[offset - 1] is '*' or '~') offset--;
        return offset == 0 || char.IsWhiteSpace(text[offset - 1]);
    }

    private static bool HasFileDelimiter(string text, int offset)
    {
        while (offset < text.Length && Trailing.Contains(text[offset])) offset++;
        return offset < text.Length && char.IsWhiteSpace(text[offset]);
    }

    private static string TrimPunctuation(string path)
    {
        var extra = path.Count(character => character == ')') - path.Count(character => character == '(');
        var end = path.Length;
        while (end > 0)
        {
            if (path[end - 1] == ')' && extra > 0) extra--;
            else if (!".,!?;:".Contains(path[end - 1])) break;
            end--;
        }
        return path[..end];
    }

    [GeneratedRegex(@"(^|\s)\p{Sc}([a-zA-Z0-9][a-zA-Z0-9:_-]*)(?=\s)", RegexOptions.CultureInvariant, 50)]
    private static partial Regex Skills();
    [GeneratedRegex("""`+[^`\r\n]+`+|\\\([^\r\n]*?\\\)|\\\[[^\r\n]*?\\\]|(?<!\\)\$(?!\s)[^$\r\n]+?(?<!\s)\$(?![A-Za-z0-9])""", RegexOptions.CultureInvariant, 50)]
    private static partial Regex ProtectedSpans();
}
