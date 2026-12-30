using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Structural rules shared by transcript rendering and search.</summary>
public static partial class TranscriptMarkdown
{
    public static string[] SplitLines(string source) =>
        source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    public readonly record struct CodeFence(char Marker, int Count, int Indent, string Language);

    public static CodeFence? ReadFence(ReadOnlySpan<char> line)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent++;
        if (indent > 3 || indent == line.Length || line[indent] is not ('`' or '~')) return null;

        var marker = line[indent];
        var end = indent;
        while (end < line.Length && line[end] == marker) end++;
        var info = line[end..].Trim();
        if (end - indent < 3 || marker == '`' && info.Contains('`')) return null;

        var languageLength = 0;
        while (languageLength < info.Length && !char.IsWhiteSpace(info[languageLength])) languageLength++;
        return new(marker, end - indent, indent, info[..languageLength].ToString());
    }

    public readonly record struct FencedCodeBlock(string Language, string Text, int QuoteDepth, bool IsClosed);

    public static bool IsFenceBlockStart(ReadOnlySpan<char> line) => ReadFenceBlockStart(line, out _) is not null;

    internal static CodeFence? ReadFenceBlockStart(ReadOnlySpan<char> line, out int quoteDepth)
    {
        // The same quote prefixes are already used by native alert and insight blocks.
        quoteDepth = ReadQuotePrefixes(ref line, maximumDepth: 8);
        return ReadFence(line);
    }

    public static FencedCodeBlock? ReadFenceBlock(string[] lines, ref int index, CancellationToken cancellation = default)
    {
        if ((uint)index >= (uint)lines.Length || ReadFenceBlockStart(lines[index], out var quoteDepth) is not { } fence)
            return null;
        var body = ReadFenceBody(lines, fence, quoteDepth, ref index, out var isClosed, cancellation);
        return new(fence.Language, body, quoteDepth, isClosed);
    }

    /// <summary>Reads an open or completed fence without treating streamed decoration as its closing line.</summary>
    public static string ReadFenceBody(string[] lines, CodeFence fence, ref int index) =>
        ReadFenceBody(lines, fence, 0, ref index, out _, default);

    private static string ReadFenceBody(string[] lines, CodeFence fence, int quoteDepth, ref int index,
        out bool isClosed, CancellationToken cancellation)
    {
        isClosed = false;
        var text = new System.Text.StringBuilder();
        var hasLine = false;
        while (++index < lines.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            ReadOnlySpan<char> line = lines[index];
            // SplitLines exposes a final empty slot for a source ending in LF.
            // That is a delimiter, not another blank code line.
            if (index == lines.Length - 1 && line.IsEmpty)
            {
                index++;
                break;
            }

            // The first shallower line belongs to the outer document, whether
            // it starts prose or a new fence. Never consume it as a closer.
            if (ReadQuotePrefixes(ref line, quoteDepth) != quoteDepth) break;
            if (IsClosingFence(line, fence))
            {
                isClosed = true;
                index++;
                break;
            }

            var remove = 0;
            while (remove < fence.Indent && remove < line.Length && line[remove] == ' ') remove++;
            if (hasLine) text.Append('\n');
            text.Append(line[remove..]);
            hasLine = true;
        }
        return text.ToString();
    }

    public static bool IsClosingFence(ReadOnlySpan<char> line, CodeFence fence)
    {
        var candidate = line.TrimStart(' ');
        if (line.Length - candidate.Length > 3 || candidate.Length < fence.Count || candidate[0] != fence.Marker)
            return false;
        var end = 0;
        while (end < candidate.Length && candidate[end] == fence.Marker) end++;
        return end >= fence.Count && candidate[end..].Trim(" \t").IsEmpty;
    }

    public static bool TryReadInlineCode(string text, int start, out string code, out int end)
    {
        code = "";
        end = start;
        if (text[start] != '`' || start > 0 && text[start - 1] == '`') return false;
        var body = start;
        while (body < text.Length && text[body] == '`') body++;
        var width = body - start;
        for (var i = body; i < text.Length;)
        {
            var tick = text.IndexOf('`', i);
            if (tick < 0) break;
            i = tick;
            while (i < text.Length && text[i] == '`') i++;
            if (i - tick != width) continue;
            code = text[body..tick].Replace('\n', ' ');
            if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Any(c => c != ' '))
                code = code[1..^1];
            end = i;
            return true;
        }
        return false;
    }

    // Recognize one complete, inert ordinary comparison of an inline numeric
    // exponent and the same spaced decimal expression, followed by a real
    // bold word. Only the literal operator's source offset is returned;
    // the existing renderer still parses the code and emphasis themselves.
    public static int? LiteralNumericExponentOffset(string source)
    {
        if (source.Length is < 16 or > 238 || source[0] == ' ' || source[^1] == ' ' ||
            source.Contains("  ", StringComparison.Ordinal)) return null;
        var tokens = source.Split(' ');
        if (tokens.Length is < 6 or > 40) return null;
        var codeIndex = -1;
        var operatorIndex = -1;
        var boldIndex = -1;
        var operatorOffset = -1;
        var cursor = 0;
        string? left = null, right = null;
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token[0] == '`')
            {
                if (codeIndex >= 0 || !TryReadInlineCode(source, cursor, out var code, out var codeEnd) ||
                    codeEnd != cursor + token.Length || token.Length != code.Length + 2) return null;
                var separator = code.IndexOf("**", StringComparison.Ordinal);
                if (separator < 1 || !Decimal(code[..separator]) || !Decimal(code[(separator + 2)..])) return null;
                left = code[..separator]; right = code[(separator + 2)..];
                codeIndex = i;
            }
            else if (token == "**")
            {
                if (operatorIndex >= 0) return null;
                operatorIndex = i; operatorOffset = cursor;
            }
            else
            {
                // One optional ordinary punctuation suffix, never a path,
                // link, citation, escape, control, or other markup character.
                var word = token[^1] is '.' or ',' or '!' or '?' ? token[..^1] : token;
                if (word.StartsWith("**", StringComparison.Ordinal))
                {
                    if (boldIndex >= 0 || word.Length is < 5 or > 36 ||
                        !word.EndsWith("**", StringComparison.Ordinal) ||
                        !word[2..^2].All(char.IsAsciiLetter)) return null;
                    boldIndex = i;
                }
                else if (word.Length == 0 || !word.All(char.IsAsciiLetterOrDigit)) return null;
            }
            cursor += token.Length + 1;
        }
        return codeIndex > 0 && operatorIndex > codeIndex + 1 && operatorIndex + 1 < tokens.Length &&
            boldIndex > operatorIndex + 1 && tokens[operatorIndex - 1] == left && tokens[operatorIndex + 1] == right
            ? operatorOffset : null;

        static bool Decimal(string value) => value.Length is >= 1 and <= 10 && value.All(char.IsAsciiDigit);
    }

    public static bool TryReadStrike(string text, int start, out string content, out int end)
    {
        content = "";
        end = start;
        if (!text.AsSpan(start).StartsWith("~~", StringComparison.Ordinal) ||
            start > 0 && text[start - 1] == '~' || start + 2 >= text.Length ||
            text[start + 2] == '~' || char.IsWhiteSpace(text[start + 2]) || IsEscaped(text, start))
            return false;
        var boundary = start + Math.Min(8192, text.Length - start);
        for (var cursor = start + 2; cursor + 1 < boundary; cursor++)
        {
            if (text[cursor] is '\n' or '\r') break;
            if (text[cursor] != '~' || text[cursor + 1] != '~' || IsEscaped(text, cursor) ||
                cursor == start + 2 || text[cursor - 1] == '~' || char.IsWhiteSpace(text[cursor - 1]) ||
                cursor + 2 < text.Length && text[cursor + 2] == '~')
                continue;
            content = text[(start + 2)..cursor];
            end = cursor + 2;
            return true;
        }
        return false;
    }

    public static int HeadingLevel(string line)
    {
        var count = line.TakeWhile(character => character == '#').Count();
        return count is > 0 and <= 6 && line.Length > count && line[count] == ' ' ? count : 0;
    }

    public static bool IsTableStart(string[] lines, int index) => index + 1 < lines.Length &&
        lines[index].Contains('|') && SplitCells(lines[index]) is { Length: > 0 } headings &&
        SplitCells(lines[index + 1]) is { Length: > 0 } separators &&
        headings.Length == separators.Length && separators.All(cell => cell.Trim(':') is { Length: >= 3 } dashes && dashes.All(c => c == '-'));

    public static string[] SplitCells(string source)
    {
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        var code = false;
        var line = source.Trim();
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '\\' && index + 1 < line.Length && line[index + 1] == '|')
                cell.Append(line[++index]);
            else if (!code && character == '\\' && TryReadNativeMath(line, index, out var math))
            {
                cell.Append(line, index, math.End - index);
                index = math.End - 1;
            }
            else if (character == '|' && !code)
            {
                if (index != 0)
                    cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                if (character == '`')
                    code = !code;
                cell.Append(character);
            }
        }
        if (line.Length > 0 && (line[^1] != '|' || cell.Length > 0))
            cells.Add(cell.ToString().Trim());
        return cells.ToArray();
    }

    public static (int Indent, int? Number, string Text)? ListMarker(string line)
    {
        var trimmed = line.TrimStart();
        var indent = line.Length - trimmed.Length;
        if (trimmed.Length < 3)
            return null;
        if ((trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
            return (indent, null, trimmed[2..]);
        var digits = trimmed.TakeWhile(char.IsAsciiDigit).Count();
        return digits > 0 && trimmed.Length > digits + 1 && trimmed[digits] is '.' or ')' && trimmed[digits + 1] == ' '
            && int.TryParse(trimmed.AsSpan(0, digits), out var number)
            ? (indent, number, trimmed[(digits + 2)..]) : null;
    }

    public static InlineFileReference? ResolveFileReference(string href, IReadOnlyList<InlineFileReference>? files) =>
        ResolveReference(href, files, allowShortened: false, out _);

    // Only a Markdown link on this turn may use a shortened path. Structured citations
    // and unrelated consumers retain exact matching; the renderer still checks ownership.
    public static InlineFileReference? ResolveChatFileReference(string href, IReadOnlyList<InlineFileReference>? files,
        out bool shortened) => ResolveReference(href, files, allowShortened: true, out shortened);

    private static InlineFileReference? ResolveReference(string href, IReadOnlyList<InlineFileReference>? files,
        bool allowShortened, out bool shortened)
    {
        shortened = false;
        if (files is not { Count: > 0 }) return null;
        var position = MarkdownFileLinks.Parse(href);
        if (position is null)
        {
            // An already-listed local file can use an extensionless name; never infer one or
            // accept an unknown scheme, share or authority in this compatibility path.
            return href.Length is > 0 and <= 4096 &&
                href.IndexOfAny(['/', '\\', ':', '#', '?']) < 0 && !href.Any(char.IsControl)
                ? files.FirstOrDefault(item => !MarkdownFileLinks.IsNetwork(item.FullPath) && item.FileName == href)
                : null;
        }
        if (MarkdownFileLinks.IsNetwork(position.Path)) return null;
        static string Normalize(string path)
        {
            // A POSIX absolute name may contain a literal backslash.
            if (path.StartsWith('/')) return path;
            var normalized = path.Replace('\\', '/');
            return normalized.StartsWith("./", StringComparison.Ordinal) ? normalized[2..] : normalized;
        }
        var path = Normalize(position.Path);
        var file = files.FirstOrDefault(item => !MarkdownFileLinks.IsNetwork(item.FullPath) && Normalize(item.FullPath) == path) ??
            files.FirstOrDefault(item => !MarkdownFileLinks.IsNetwork(item.FullPath) && Normalize(item.FileName) == path);
        if (file is null && allowShortened)
        {
            file = UniqueRecordedSuffix(position.Path, files);
            shortened = file is not null;
        }
        if (file is null || position.Line is not { } line) return file;
        var range = position.EndLine is { } end
            ? FormattableString.Invariant($"L{line}-L{end}") : FormattableString.Invariant($"L{line}");
        return file with { LineRange = range, Column = position.Column };
    }

    private static InlineFileReference? UniqueRecordedSuffix(string path, IReadOnlyList<InlineFileReference> files)
    {
        // Never manufacture a path or probe a directory. A repeated project name is
        // already a segment of the recorded absolute path, so it needs no special case.
        if (!path.Contains('/') || path.Contains(':') || path.Contains('\\') ||
            path.Split('/').Any(part => part is "" or "." or ".." or "~")) return null;

        var suffix = "/" + path;
        InlineFileReference? match = null;
        foreach (var entry in files)
        {
            if (entry.FullPath is not { Length: > 0 and <= 4096 } full || MarkdownFileLinks.IsNetwork(full)) continue;
            var drive = full.Length >= 3 && char.IsAsciiLetter(full[0]) && full[1] == ':' && full[2] is '/' or '\\';
            if (!drive && !full.StartsWith('/')) continue;
            // Backslashes in POSIX names are literal characters, not path boundaries.
            var candidate = drive ? full.Replace('\\', '/') : full;
            if (!candidate.EndsWith(suffix, StringComparison.Ordinal) || candidate.Any(char.IsControl) ||
                candidate.Split('/').Any(part => part is "." or "..")) continue;
            if (match is not null && match.FullPath != full) return null;
            match ??= entry;
        }
        return match;
    }

    public static string FileReferenceLabel(InlineFileReference file)
    {
        var range = file.LineRange?.TrimStart('L');
        return string.IsNullOrEmpty(range) ? file.FileName : $"{file.FileName}:{range}";
    }

    public static bool TryReadStandaloneImage(string trimmedLine, out string alt, out string target)
    {
        if (TryReadInlineImage(trimmedLine, 0, out alt, out target, out var end) && end == trimmedLine.Length)
            return true;
        alt = "";
        target = "";
        return false;
    }

    public static bool TryReadInlineImage(string text, int start, out string alt, out string target, out int end)
    {
        alt = "";
        target = "";
        end = start;
        if (start + 4 >= text.Length || text[start] != '!' || text[start + 1] != '[') return false;
        var labelEnd = text.IndexOf("](", start + 2, StringComparison.Ordinal);
        if (labelEnd < 0) return false;
        var destStart = labelEnd + 2;
        var linkEnd = FindLinkDestinationEnd(text, destStart);
        if (linkEnd <= destStart) return false;
        alt = text[(start + 2)..labelEnd];
        target = text[destStart..linkEnd].Trim();
        if (target.Length == 0) return false;
        end = linkEnd + 1;
        return true;
    }

    private static int FindLinkDestinationEnd(string text, int start)
    {
        var depth = 0;
        var angle = start < text.Length && text[start] == '<';
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '\r' or '\n') return -1;
            if (angle)
            {
                if (ch == '>') angle = false;
                continue;
            }
            if (ch == '\\' && i + 1 < text.Length) { i++; continue; }
            if (ch == '(') depth++;
            else if (ch == ')')
            {
                if (depth == 0) return i;
                depth--;
            }
        }
        return -1;
    }

}
