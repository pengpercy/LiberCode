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

    public static bool IsMoney(string query) => query.Length is > 0 and <= 128 && Money().IsMatch(query);

    public static bool IsNonFileReference(string candidate) => candidate.Length is > 0 and <= 512 &&
        (Scoped().IsMatch(candidate) || Decorator().IsMatch(candidate));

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
                var link = DisplayFileLink().Match(text, cursor, Math.Min(1024, text.Length - cursor));
                if (!link.Success || link.Index != cursor || !HasFileDelimiter(text, link.Index + link.Length)) continue;
                var encoded = link.Groups["path"].Value;
                var decoded = Uri.UnescapeDataString(encoded);
                if (decoded.Length == 0 || decoded.Any(char.IsControl) || MarkdownFileLinks.IsNetwork(decoded) ||
                    Scheme().IsMatch(decoded) && !(decoded.Length >= 3 && decoded[2] is '/' or '\\' &&
                        char.IsAsciiLetter(decoded[0]) && decoded[1] == ':'))
                    continue;
                var path = ComposerFileLink.ReadEncodedPath(encoded, decoded);
                var label = LabelEscape().Replace(link.Groups["label"].Value, match =>
                    match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value == "1" ? "[" : "]");
                if (!string.Equals(label, Basename(path), StringComparison.Ordinal)) continue;
                Add(ComposerInlineTokenKind.Mention, path, cursor, cursor + link.Length);
                cursor += link.Length - 1;
            }

            if (!linksOnly)
            {
                foreach (Match match in Mentions().Matches(text))
                {
                    var start = match.Index + match.Groups[1].Length;
                    var isQuoted = match.Groups[2].Success;
                    var source = isQuoted ? match.Groups[2].Value : match.Groups[3].Value;
                    var path = isQuoted ? QuotedPathEscape().Replace(source, "$1") : TrimPunctuation(source);
                    if (path.Length == 0 || path.Any(char.IsControl) || MarkdownFileLinks.IsNetwork(path) ||
                        !isQuoted && IsNonFileReference(path)) continue;
                    Add(ComposerInlineTokenKind.Mention, path, start,
                        match.Index + match.Length - (isQuoted ? 0 : source.Length - path.Length));
                }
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
            if (matches.Count > 0)
            {
                var masked = text.ToCharArray();
                foreach (var match in matches.Where(match => match.Kind == ComposerInlineTokenKind.Mention && match.Source[0] == '['))
                    masked.AsSpan(match.Start, match.End - match.Start).Fill('x');
                var literalRanges = ProtectedSpans().Matches(new string(masked)).Cast<Match>().ToArray();
                matches.RemoveAll(token => literalRanges.Any(range => token.Start < range.Index + range.Length && token.End > range.Index));
            }

            var resolved = new List<ComposerInlineToken>(matches.Count);
            var end = 0;
            foreach (var match in matches.OrderBy(match => match.Start).ThenByDescending(match => match.End))
            {
                if (match.Start < end) continue;
                resolved.Add(match);
                end = match.End;
            }
            return resolved;

            void Add(ComposerInlineTokenKind kind, string value, int start, int finish) =>
                matches.Add(new(kind, value, text[start..finish], start, finish));
        }
        catch (RegexMatchTimeoutException) { return []; }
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

    [GeneratedRegex(@"\G\[(?<label>(?:\\.|[^\[\]\\]){0,512})\]\((?<path>[^)\s]+)\)", RegexOptions.CultureInvariant, 50)]
    private static partial Regex DisplayFileLink();
    [GeneratedRegex("""(^|\s)@(?:"((?:\\.|[^"\\])*)"|([^\s@"]+))(?=\s)""", RegexOptions.CultureInvariant, 50)]
    private static partial Regex Mentions();
    [GeneratedRegex(@"(^|\s)\p{Sc}([a-zA-Z0-9][a-zA-Z0-9:_-]*)(?=\s)", RegexOptions.CultureInvariant, 50)]
    private static partial Regex Skills();
    [GeneratedRegex(@"^\.?[0-9][0-9,._]*(?:[kKmMbBtT]|[eE][0-9]+)?[.,;:!?)]*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 50)]
    private static partial Regex Money();
    [GeneratedRegex("""^[a-z0-9][a-z0-9._-]*/[a-z0-9][a-z0-9._-]*(?:/[^\s@"]+)*$""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 50)]
    private static partial Regex Scoped();
    [GeneratedRegex(@"^[\p{L}_$][\p{L}\p{N}\p{M}_.$\u200c\u200d]*\(", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 50)]
    private static partial Regex Decorator();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 50)]
    private static partial Regex Scheme();
    [GeneratedRegex(@"\\(.)|&#9(1|3);", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 50)]
    private static partial Regex LabelEscape();
    [GeneratedRegex("""\\(["\\])""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 50)]
    private static partial Regex QuotedPathEscape();
    [GeneratedRegex("""`+[^`\r\n]+`+|\\\([^\r\n]*?\\\)|\\\[[^\r\n]*?\\\]|(?<!\\)\$(?!\s)[^$\r\n]+?(?<!\s)\$(?![A-Za-z0-9])""", RegexOptions.CultureInvariant, 50)]
    private static partial Regex ProtectedSpans();
}
