using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

public enum ShellCommandTokenKind { Plain, Command, Keyword, Option, String, Variable, Operator, Comment, Number }
public sealed record ShellCommandToken(string Text, ShellCommandTokenKind Kind);
public enum ShellCommandDisplayLanguage { ShellScript, PowerShell }
public sealed record ShellCommandPresentation(ShellCommandDisplayLanguage Language, IReadOnlyList<ShellCommandToken> Tokens);

/// <summary>Bounded display lexing only. It never expands variables, unwraps scripts or evaluates a command.</summary>
public static class ShellCommandHighlight
{
    public const int MaximumTokens = 2_000;
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "then", "else", "elif", "fi", "case", "in", "esac", "while", "until", "for", "do", "done",
        "function", "select", "foreach", "switch", "break", "continue", "return", "exit", "try", "catch", "finally",
    };

    public static IReadOnlyList<ShellCommandToken> Tokenize(string? source) => Analyze(source).Tokens;

    // The actual work-log display consumes these tokens. Classification is
    // lexical only and never opens a path or interprets a command's effects.
    // The separate internal Markdown Bash lexer keeps its ordinary mode.
    public static ShellCommandPresentation Analyze(string? source)
    {
        if (string.IsNullOrEmpty(source)) return new(ShellCommandDisplayLanguage.ShellScript, []);
        var text = WithVisibleControls(source);
        if (IsLiteralPowerShellCall(source))
            return new(ShellCommandDisplayLanguage.PowerShell, Tokenize(text, escapeControls: false, powerShell: true));
        return new(ShellCommandDisplayLanguage.ShellScript,
            (ReferenceEquals(source, text) ? TryInlineInterpreter(text) ?? TryLiteralNodeLoginWrapper(text) ?? TryLiteralPythonLoginWrapper(text) : null) ??
            TryHereDocument(text) ?? Tokenize(text, escapeControls: false));
    }

    private static bool IsLiteralPowerShellCall(string source)
    {
        // Only an explicit leading call operator and one bounded literal
        // .ps1 path are admitted. In particular &> and &>> remain Bash.
        if (source.Length > 8192 || source.Any(ch => char.IsWhiteSpace(ch) && !HorizontalSpace(ch) ||
                char.IsControl(ch) && ch != '\t' || ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
            return false;
        var index = 0;
        while (index < source.Length && HorizontalSpace(source[index])) index++;
        if (index == source.Length || source[index++] != '&') return false;
        while (index < source.Length && HorizontalSpace(source[index])) index++;
        if (index == source.Length) return false;
        var quote = source[index] is '\'' or '"' ? source[index++] : '\0';
        var start = index;
        while (index < source.Length && (quote != '\0' ? source[index] != quote : !HorizontalSpace(source[index]))) index++;
        var path = source.AsSpan(start, index - start);
        if (quote != '\0' && (index == source.Length || source[index++] != quote)) return false;
        if (index < source.Length && !HorizontalSpace(source[index])) return false;
        if (path.Length is <= 4 or > 1024 || !path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return false;
        var basename = path.LastIndexOfAny('/', '\\') + 1;
        if (path.Length - basename <= 4) return false;
        for (var i = 0; i < path.Length; i++)
        {
            var ch = path[i];
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' or '/' or '\\' || quote != '\0' && ch == ' ') continue;
            if (ch == ':' && i == 1 && char.IsAsciiLetter(path[0]) && path.Length > 2 && path[2] is '/' or '\\') continue;
            return false;
        }

        // Avoid choosing a dialect for compound or ambiguous statements.
        // For admitted calls the only new lexical rule is a closed,
        // non-nested PowerShell block comment outside a quoted argument.
        while (index < source.Length)
        {
            var ch = source[index];
            if (HorizontalSpace(ch)) { index++; continue; }
            if (ch == '<' && source.AsSpan(index).StartsWith("<#", StringComparison.Ordinal))
            {
                if (index == 0 || !HorizontalSpace(source[index - 1])) return false;
                var end = source.IndexOf("#>", index + 2, StringComparison.Ordinal);
                if (end < 0 || source.AsSpan(index + 2, end - index - 2).Contains("<#", StringComparison.Ordinal)) return false;
                index = end + 2;
                if (index < source.Length && !HorizontalSpace(source[index])) return false;
                continue;
            }
            if (ch == '#' && (index == 0 || HorizontalSpace(source[index - 1]))) return true;
            if (ch is '\'' or '"')
            {
                if (index > 0 && !HorizontalSpace(source[index - 1])) return false;
                var end = source.IndexOf(ch, index + 1);
                if (end < 0 || source.AsSpan(index + 1, end - index - 1).Contains('`') ||
                    ch == '"' && source.AsSpan(index + 1, end - index - 1).Contains('\\')) return false;
                index = end + 1;
                // Escapes/concatenated quoted segments are left to the old lexer.
                if (index < source.Length && !HorizontalSpace(source[index])) return false;
                continue;
            }
            if (ch is ';' or '|' or '&' or '<' or '>' or '(' or ')' or '{' or '}' or '$' or '`' or '\\' or '=') return false;
            index++;
        }
        return true;
    }

    private static bool HorizontalSpace(char value) => value is ' ' or '\t';

    // A direct, single quoted interpreter argument is only a display span.
    // Do not decode shell words, infer wrappers/paths, or recognize compound commands.
    private static IReadOnlyList<ShellCommandToken>? TryInlineInterpreter(string text)
    {
        if (text.Length > 8192 || text.Any(ch => char.IsControl(ch) && ch != '\t' ||
                char.IsWhiteSpace(ch) && !HorizontalSpace(ch))) return null;
        var start = 0;
        while (start < text.Length && HorizontalSpace(text[start])) start++;
        var rest = text.AsSpan(start);
        const string python = "python3 -c ";
        const string node = "node --eval ";
        const string sqlite = "sqlite3 ";
        string language;
        var quoteStart = start;
        if (rest.StartsWith(python, StringComparison.Ordinal))
        {
            language = "python";
            quoteStart += python.Length;
        }
        else if (rest.StartsWith(node, StringComparison.Ordinal))
        {
            language = "javascript";
            quoteStart += node.Length;
        }
        else if (rest.StartsWith(sqlite, StringComparison.Ordinal))
        {
            language = "sql";
            var databaseStart = start + sqlite.Length;
            var databaseEnd = databaseStart;
            while (databaseEnd < text.Length && !HorizontalSpace(text[databaseEnd])) databaseEnd++;
            var database = text.AsSpan(databaseStart, databaseEnd - databaseStart);
            // Only a simple, unquoted .db basename is admitted, never an
            // option, URI, path traversal or shell expansion. No file is read.
            if (database.Length is <= 3 or > 128 || !char.IsAsciiLetterOrDigit(database[0]) ||
                !database.EndsWith(".db", StringComparison.Ordinal)) return null;
            foreach (var ch in database)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '-' or '_')) return null;
            quoteStart = databaseEnd;
        }
        else return null;

        while (quoteStart < text.Length && HorizontalSpace(text[quoteStart])) quoteStart++;
        if (quoteStart == text.Length || text[quoteStart] is not ('\'' or '"')) return null;
        var quote = text[quoteStart];
        var end = text.IndexOf(quote, quoteStart + 1);
        if (end <= quoteStart + 1) return null;
        var script = text.AsSpan(quoteStart + 1, end - quoteStart - 1);
        if (script.Trim().IsEmpty) return null;
        foreach (var ch in script)
            if (ch is '\\' or '$' or '`' or '\'' or '"' or ';' or '!' or '%' or '^' or '&' or '|' or '<' or '>' ||
                char.IsControl(ch) || char.IsSurrogate(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format)
                return null;
        for (var i = end + 1; i < text.Length; i++)
            if (!HorizontalSpace(text[i])) return null;
        return JoinEmbeddedBody(text, quoteStart + 1, end, language, quoted: true);
    }

    // Narrow passive Codex login-wrapper display. The two backslash-quote
    // delimiters are literal source boundaries, not decoded shell words.
    // Every emitted token is a slice of this source; no command, path,
    // interpreter or decoded wrapper is constructed for execution.
    private static IReadOnlyList<ShellCommandToken>? TryLiteralNodeLoginWrapper(string text)
    {
        const string outer = "/bin/bash -lc ";
        const string inner = "node -e ";
        const string quote = "\"";
        const string escapedQuote = "\\\"";
        const string prefix = outer + quote + inner + escapedQuote;
        const string suffix = escapedQuote + quote;
        if (text.Length > 8192 || !text.StartsWith(prefix, StringComparison.Ordinal) ||
            !text.EndsWith(suffix, StringComparison.Ordinal) || text.Length <= prefix.Length + suffix.Length)
            return null;
        var body = text.AsSpan(prefix.Length, text.Length - prefix.Length - suffix.Length);
        if (body.Trim().IsEmpty) return null;
        var singleQuoted = false;
        for (var i = 0; i < body.Length; i++)
        {
            var ch = body[i];
            if (ch == '\'') { singleQuoted = !singleQuoted; continue; }
            // Admit only the simple ASCII literals, identifiers and syntax
            // needed by this direct single-line Node display slice. No other
            // escapes, shell metacharacters, interpolation or wrapper layers.
            if (char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '\t' or '_' or '-' or '.' or
                '(' or ')' or '{' or '}' or '[' or ']' or ',' or ';' or '=') continue;
            if (ch == '>' && i > 0 && body[i - 1] == '=') continue;
            return null;
        }
        if (singleQuoted) return null;

        // The existing bounded JS mapper uses offsets inside this exact raw
        // body only. Outer and inner shell slices keep the ordinary lexer;
        // both raw escape delimiters and outer quotes remain visible strings.
        var originalBody = body.ToString();
        if (JoinEmbeddedBody(originalBody, 0, originalBody.Length, "javascript") is not { } bodyTokens)
            return null;
        var tokens = Tokenize(text[..outer.Length], escapeControls: false).ToList();
        tokens.Add(new(text.Substring(outer.Length, quote.Length), ShellCommandTokenKind.String));
        tokens.AddRange(Tokenize(text.Substring(outer.Length + quote.Length, inner.Length), escapeControls: false));
        tokens.Add(new(text.Substring(prefix.Length - escapedQuote.Length, escapedQuote.Length), ShellCommandTokenKind.String));
        tokens.AddRange(bodyTokens);
        var end = text.Length - suffix.Length;
        tokens.Add(new(text.Substring(end, escapedQuote.Length), ShellCommandTokenKind.String));
        tokens.Add(new(text[^quote.Length..], ShellCommandTokenKind.String));
        return tokens.Count <= MaximumTokens ? tokens.AsReadOnly() : null;
    }

    // Only the canonical literal bare-bash Python spelling. The outer double
    // quotes and inner single quotes are raw source boundaries; the body is
    // styled as inert text, not decoded or interpreted as a command.
    private static IReadOnlyList<ShellCommandToken>? TryLiteralPythonLoginWrapper(string text)
    {
        const string outer = "bash -lc ";
        const string outerQuote = "\"";
        const string inner = "python3 -c ";
        const string innerQuote = "'";
        const string prefix = outer + outerQuote + inner + innerQuote;
        const string suffix = innerQuote + outerQuote;
        if (text.Length > 8192 || !text.StartsWith(prefix, StringComparison.Ordinal) ||
            !text.EndsWith(suffix, StringComparison.Ordinal) || text.Length <= prefix.Length + suffix.Length)
            return null;
        var body = text.AsSpan(prefix.Length, text.Length - prefix.Length - suffix.Length);
        if (body.Trim().IsEmpty) return null;
        foreach (var ch in body)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not (' ' or '_' or '.' or '(' or ')' or '[' or ']' or '+' or '-' or '*' or ','))
                return null;

        // Reuse the bounded Python span mapper on the exact literal body
        // alone; no shell word decoding, reconstructed executable or path.
        var originalBody = body.ToString();
        if (JoinEmbeddedBody(originalBody, 0, originalBody.Length, "python") is not { } bodyTokens)
            return null;
        var tokens = Tokenize(text[..outer.Length], escapeControls: false).ToList();
        tokens.Add(new(text.Substring(outer.Length, outerQuote.Length), ShellCommandTokenKind.String));
        tokens.AddRange(Tokenize(text.Substring(outer.Length + outerQuote.Length, inner.Length), escapeControls: false));
        tokens.Add(new(text.Substring(prefix.Length - innerQuote.Length, innerQuote.Length), ShellCommandTokenKind.String));
        tokens.AddRange(bodyTokens);
        var end = text.Length - suffix.Length;
        tokens.Add(new(text.Substring(end, innerQuote.Length), ShellCommandTokenKind.String));
        tokens.Add(new(text[^outerQuote.Length..], ShellCommandTokenKind.String));
        return tokens.Count <= MaximumTokens ? tokens.AsReadOnly() : null;
    }

    // Color a single, closed literal here-document body as inert text. Markdown's internal
    // shell lexer does not use this path, and no words are decoded or evaluated.
    private static IReadOnlyList<ShellCommandToken>? TryHereDocument(string text)
    {
        if (text.Length > 8192) return null;
        var newline = text.IndexOf('\n');
        if (newline < 0) return null;
        var header = text.AsSpan(0, newline);
        if (!header.IsEmpty && header[^1] == '\r') header = header[..^1];
        header = header.TrimEnd(" \t");
        const string python3 = "python3 - <<'";
        const string python = "python - <<'";
        var prefixLength = header.StartsWith(python3, StringComparison.Ordinal) ? python3.Length
            : header.StartsWith(python, StringComparison.Ordinal) ? python.Length : 0;
        var language = "python";
        const string cat = "cat > ";
        const string redirect = " <<'";
        const string kubectl = "kubectl apply -f - <<'";
        if (prefixLength == 0 && header.StartsWith(cat, StringComparison.Ordinal))
        {
            var rest = header[cat.Length..];
            var split = rest.IndexOf(redirect, StringComparison.Ordinal);
            if (split <= 0 || !IsLiteralTypeScriptFilename(rest[..split])) return null;
            prefixLength = cat.Length + split + redirect.Length;
            language = "typescript";
        }
        else if (prefixLength == 0 && header.StartsWith(kubectl, StringComparison.Ordinal))
        {
            prefixLength = kubectl.Length;
            language = "yaml";
        }
        if (prefixLength == 0 || header.Length <= prefixLength + 1 || header[^1] != '\'') return null;
        var delimiter = header[prefixLength..^1];
        if (delimiter.Length > 32 || !char.IsAsciiLetter(delimiter[0]) && delimiter[0] != '_') return null;
        foreach (var ch in delimiter)
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '_') return null;
        if (language == "yaml" && !delimiter.Equals("YAML", StringComparison.OrdinalIgnoreCase)) return null;

        var bodyStart = newline + 1;
        for (var lineStart = bodyStart; lineStart < text.Length;)
        {
            var remainder = text.AsSpan(lineStart);
            var next = remainder.IndexOf('\n');
            var line = next < 0 ? remainder : remainder[..next];
            if (next >= 0 && !line.IsEmpty && line[^1] == '\r') line = line[..^1];
            if (line.SequenceEqual(delimiter))
            {
                if (lineStart == bodyStart || next >= 0 && next != remainder.Length - 1) return null;
                return JoinEmbeddedBody(text, bodyStart, lineStart, language);
            }
            if (next < 0) break;
            lineStart += next + 1;
        }
        return null;
    }

    // Intentionally lexical, not an OS path resolution: only straightforward
    // relative ASCII spellings with the supported extension are recognized.
    private static bool IsLiteralTypeScriptFilename(ReadOnlySpan<char> path)
    {
        if (!path.EndsWith(".ts", StringComparison.Ordinal)) return false;
        for (var start = 0; start < path.Length;)
        {
            var remaining = path[start..];
            var slash = remaining.IndexOf('/');
            var segment = slash < 0 ? remaining : remaining[..slash];
            if (segment.IsEmpty || segment.SequenceEqual(".") || segment.SequenceEqual("..")) return false;
            foreach (var ch in segment)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')) return false;
            if (slash < 0) return true;
            start += slash + 1;
        }
        return false;
    }

    private static IReadOnlyList<ShellCommandToken>? JoinEmbeddedBody(string text, int start, int end, string language, bool quoted = false)
    {
        var body = text[start..end];
        var tokens = Tokenize(text[..(quoted ? start - 1 : start)], escapeControls: false).ToList();
        if (quoted) tokens.Add(new(text[(start - 1)..start], ShellCommandTokenKind.String));
        var offset = 0;
        foreach (var span in MarkdownCodeHighlight.Tokenize(language, body))
        {
            if (span.Start < offset || span.Length <= 0 || span.Start > body.Length - span.Length) return null;
            if (span.Start > offset) tokens.Add(new(body[offset..span.Start], ShellCommandTokenKind.Plain));
            offset = span.Start + span.Length;
            var kind = span.Tone switch
            {
                MarkdownCodeTone.Keyword => ShellCommandTokenKind.Keyword,
                MarkdownCodeTone.Comment => ShellCommandTokenKind.Comment,
                MarkdownCodeTone.String => ShellCommandTokenKind.String,
                MarkdownCodeTone.Number => ShellCommandTokenKind.Number,
                MarkdownCodeTone.Operator => ShellCommandTokenKind.Operator,
                MarkdownCodeTone.Type => ShellCommandTokenKind.Option,
                MarkdownCodeTone.Name => ShellCommandTokenKind.Command,
                _ => ShellCommandTokenKind.Plain,
            };
            tokens.Add(new(body[span.Start..offset], kind));
            if (tokens.Count > MaximumTokens) return null;
        }
        if (offset < body.Length) tokens.Add(new(body[offset..], ShellCommandTokenKind.Plain));
        if (quoted) tokens.Add(new(text[end..(end + 1)], ShellCommandTokenKind.String));
        tokens.AddRange(Tokenize(text[(quoted ? end + 1 : end)..], escapeControls: false));
        return tokens.Count <= MaximumTokens ? tokens.AsReadOnly() : null;
    }

    internal static IReadOnlyList<ShellCommandToken> Tokenize(string? source, bool escapeControls, bool powerShell = false)
    {
        if (string.IsNullOrEmpty(source)) return [];
        var text = escapeControls ? WithVisibleControls(source) : source;
        var result = new List<ShellCommandToken>();
        var command = true;
        for (var i = 0; i < text.Length;)
        {
            if (result.Count >= MaximumTokens)
            {
                result.Add(new(text[i..], ShellCommandTokenKind.Plain));
                break;
            }

            var start = i;
            var first = text[i++];
            ShellCommandTokenKind kind;
            if (char.IsWhiteSpace(first))
            {
                if (first is '\n' or '\r') command = true;
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    if (text[i] is '\n' or '\r') command = true;
                    i++;
                }
                kind = ShellCommandTokenKind.Plain;
            }
            else if (powerShell && first == '<' && i < text.Length && text[i] == '#' &&
                     text.IndexOf("#>", i + 1, StringComparison.Ordinal) is var close && close >= 0)
            {
                i = close + 2;
                kind = ShellCommandTokenKind.Comment;
            }
            else if (first == '#')
            {
                while (i < text.Length && text[i] is not ('\n' or '\r')) i++;
                kind = ShellCommandTokenKind.Comment;
            }
            else if (first is '\'' or '"')
            {
                while (i < text.Length)
                {
                    var next = text[i++];
                    if (next == first) break;
                    if (first == '"' && next is '\\' or '`' && i < text.Length) i++;
                }
                kind = ShellCommandTokenKind.String;
                command = false;
            }
            else if (first == '$')
            {
                if (i < text.Length && text[i] == '{')
                {
                    i++;
                    while (i < text.Length && text[i] is not ('}' or '\n' or '\r')) i++;
                    if (i < text.Length && text[i] == '}') i++;
                }
                else if (i < text.Length && text[i] is '?' or '#' or '$' or '@' or '*' or '!')
                    i++;
                else
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or ':')) i++;
                kind = ShellCommandTokenKind.Variable;
                command = false;
            }
            else if (IsOperator(first))
            {
                if (i < text.Length && text[i] == first && first is '|' or '&' or '<' or '>' or ';' or '=') i++;
                else if (first == '>' && i < text.Length && text[i] == '&') i++;
                kind = ShellCommandTokenKind.Operator;
                if (first is '|' or '&' or ';' or '(' or '{') command = true;
            }
            else
            {
                if (first is '\\' or '`' && i < text.Length) i++;
                while (i < text.Length && !char.IsWhiteSpace(text[i]) && !IsOperator(text[i]) && text[i] is not ('\'' or '"' or '$'))
                {
                    if (text[i++] is '\\' or '`' && i < text.Length) i++;
                }
                var word = text.AsSpan(start, i - start);
                if (command && Keywords.Contains(word.ToString()))
                    kind = ShellCommandTokenKind.Keyword;
                else
                {
                    kind = first == '-' && word.Length > 1 && (char.IsLetter(word[1]) || word[1] == '-')
                        ? ShellCommandTokenKind.Option
                        : IsNumber(word) ? ShellCommandTokenKind.Number
                        : command ? ShellCommandTokenKind.Command : ShellCommandTokenKind.Plain;
                    command = false;
                }
            }
            result.Add(new(text[start..i], kind));
        }
        return result.AsReadOnly();
    }

    private static bool IsOperator(char value) => value is '|' or '&' or ';' or '<' or '>' or '=' or '(' or ')' or '{' or '}';
    private static bool IsNumber(ReadOnlySpan<char> value) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _) ||
        value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
        ulong.TryParse(value[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);

    private static string WithVisibleControls(string text)
    {
        if (!text.Any(NeedsMarker)) return text;
        var result = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (!NeedsMarker(ch)) result.Append(ch);
            else if (ch is < ' ') result.Append((char)('\u2400' + ch));
            else if (ch == '\u007f') result.Append('\u2421');
            else result.Append($"⟦U+{(int)ch:X4}⟧");
        }
        return result.ToString();

        static bool NeedsMarker(char ch) => ch is not ('\r' or '\n' or '\t') &&
            (char.IsControl(ch) || ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');
    }
}
