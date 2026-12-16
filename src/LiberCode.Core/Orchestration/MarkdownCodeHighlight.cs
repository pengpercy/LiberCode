using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace LiberCode.Core.Orchestration;

public enum MarkdownCodeTone { Plain, Keyword, Type, String, Number, Comment, Name, Operator, Added, Removed }

public readonly record struct MarkdownCodeSpan(int Start, int Length, MarkdownCodeTone Tone);

/// <summary>Bounded, presentation-only highlighting. Offsets always refer to the original text.</summary>
public static class MarkdownCodeHighlight
{
    public const int MaxStyledSpans = 2_048;
    private const int MaxStyledCharacters = 65_536;

    private sealed record Rules(
        string? LineComment, string? BlockStart, string? BlockEnd, HashSet<string> Words, HashSet<string> Types,
        bool SingleQuote = true, bool Backtick = false, bool TripleQuote = false,
        bool Keys = false, bool Calls = true, bool Verbatim = false, bool SqlQuotes = false);

    private static HashSet<string> Words(string source, bool ignoreCase = false) =>
        new(source.Split(' ', StringSplitOptions.RemoveEmptyEntries), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static Rules CStyle(string keywords, string types = "", bool backtick = false, bool triple = false, bool verbatim = false) =>
        new("//", "/*", "*/", Words(keywords), Words(types), Backtick: backtick, TripleQuote: triple, Verbatim: verbatim);

    private static readonly Rules CSharp = CStyle(
        "abstract as async await base break case catch checked class const continue default delegate do else enum event false finally fixed for foreach from get goto if in init interface internal is join let lock namespace new null operator out override params partial private protected public readonly record ref required return sealed select set sizeof stackalloc static struct switch this throw true try typeof unchecked unsafe using var virtual volatile where while with yield",
        "bool byte char decimal double dynamic float int long nint nuint object sbyte short string uint ulong ushort void", triple: true, verbatim: true);
    private static readonly Rules Java = CStyle(
        "abstract assert break case catch class const continue default do else enum extends false final finally for if implements import instanceof interface native new null package permits private protected public record return sealed static super switch synchronized this throw throws transient true try var volatile while yield",
        "boolean byte char double float int long short void String", triple: true);
    private static readonly Rules JavaScript = CStyle(
        "as async await break case catch class const continue debugger default delete do else export extends false finally for from function if implements import in instanceof interface let new null of private protected public readonly return static super switch this throw true try type typeof undefined var void while with yield keyof satisfies",
        "any bigint boolean never number object string symbol unknown",
        backtick: true);
    private static readonly Rules C = CStyle(
        "alignas auto break case class const constexpr continue default delete do else enum explicit extern false for if inline namespace new nullptr private protected public return sizeof static struct switch template this true try typedef typename union using volatile while",
        "bool char double float int long short signed unsigned void");
    private static readonly Rules Python = new("#", null, null,
        Words("and as assert async await break case class continue def del elif else except False finally for from global if import in is lambda match None nonlocal not or pass raise return True try while with yield"),
        Words("bool bytes dict float int list object range set str tuple"), TripleQuote: true);
    private static readonly Rules Go = CStyle(
        "break case chan const continue default defer else fallthrough for func go goto if import interface map nil package range return select struct switch type var",
        "any bool byte complex64 error float32 float64 int int64 rune string uint uint64", backtick: true);
    private static readonly Rules Rust = CStyle(
        "as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while",
        "bool char f32 f64 i8 i16 i32 i64 i128 isize str u8 u16 u32 u64 u128 usize");
    private static readonly Rules Sql = new("--", "/*", "*/",
        Words("add all alter and as asc begin between by case cast commit create cross delete desc distinct drop else end exists false from full group having in index inner insert into is join left like limit not null offset on or order outer over partition primary recursive references right rollback select set table then true union unique update using values view when where with", true),
        Words("bigint boolean char date decimal integer json numeric text timestamp varchar", true), Backtick: true, SqlQuotes: true);
    private static readonly Rules Json = new(null, null, null, Words("false null true"), [], SingleQuote: false, Keys: true, Calls: false);
    private static readonly Rules Yaml = new("#", null, null, Words("false null true", true), [], Keys: true, Calls: false);
    private static readonly Rules PowerShell = new("#", "<#", "#>",
        Words("begin break catch class continue do else elseif end enum exit filter finally for foreach function if param process return switch throw trap try until using while workflow", true), []);
    private static readonly Rules Css = new(null, "/*", "*/", Words("auto block flex grid inline inherit none important relative absolute fixed"), [], Keys: true);

    // Repeated mounts can reuse lexical work, never UI objects or source strings.
    private static readonly WeightedLruCache<(string Language, string Digest), IReadOnlyList<MarkdownCodeSpan>>
        Highlights = new(maxEntries: 128, maxBytes: 1024 * 1024);

    public static IReadOnlyList<MarkdownCodeSpan> Tokenize(string language, string source)
    {
        if (source.Length == 0 || language.Length is 0 or > 64) return [];
        var name = language.ToLowerInvariant();
        if (name is "text" or "plaintext") return [];
        if (source.Length > MaxStyledCharacters) return Parse(name, source);

        // Hash the original UTF-16 units: offsets must distinguish even malformed
        // surrogate pairs. Do not retain the code or hold a lock during parsing.
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(MemoryMarshal.AsBytes(source.AsSpan()), digest);
        var key = (name, Convert.ToHexString(digest));
        if (Highlights.Get(key) is { } hit) return hit;
        var spans = Parse(name, source);
        if (spans.Count == 0) return spans;
        var frozen = Array.AsReadOnly(spans.ToArray());
        // Include a conservative allowance for digest, language, index, node and wrappers.
        Highlights.Set(key, frozen, 512 + 16 * frozen.Count);
        return frozen;
    }

    public readonly record struct TypeScriptWork(int ReusedCharacters, int ScannedCharacters);

    /// <summary>One current TypeScript fence. No global cache holds its raw source.</summary>
    public sealed class TypeScriptDocument
    {
        private string _source = "";
        private IReadOnlyList<MarkdownCodeSpan> _spans = [];
        private int _neutralLine, _neutralSpanCount;

        public TypeScriptWork LastWork { get; private set; }

        public IReadOnlyList<MarkdownCodeSpan> Update(string source)
        {
            var reusable = source.Length <= MaxStyledCharacters && _neutralLine > 0 &&
                source.Length >= _neutralLine &&
                source.AsSpan(0, _neutralLine).SequenceEqual(_source.AsSpan(0, _neutralLine));
            var start = reusable ? _neutralLine : 0;
            var retained = reusable ? _neutralSpanCount : 0;
            var work = new LexWork(start, retained);
            var suffix = Parse("typescript", source, start, retained, work);
            var result = retained == 0
                ? Array.AsReadOnly(suffix.ToArray())
                : Array.AsReadOnly(_spans.Take(retained).Concat(suffix).ToArray());
            LastWork = new(start, work.ScannedTo - start);
            if (source.Length is > 0 and <= MaxStyledCharacters)
            {
                _source = source;
                _spans = result;
                _neutralLine = work.NeutralLine;
                _neutralSpanCount = work.NeutralSpanCount;
            }
            else
            {
                _source = "";
                _spans = [];
                _neutralLine = _neutralSpanCount = 0;
            }
            return result;
        }
    }

    private sealed class LexWork(int start, int retained)
    {
        public int ScannedTo = start;
        public int NeutralLine = start;
        public int NeutralSpanCount = retained;
    }

    private static IReadOnlyList<MarkdownCodeSpan> Parse(string name, string source,
        int from = 0, int retained = 0, LexWork? work = null)
    {
        if (name is "sh" or "bash" or "shell" or "zsh" or "shellscript" or "fish")
            return Shell(source);
        if (name is "diff" or "patch") return Diff(source);
        if (name is "html" or "xml" or "svg") return Markup(source);
        var rules = name switch
        {
            "cs" or "csharp" or "c#" or "dotnet" => CSharp,
            "java" => Java,
            "js" or "javascript" or "jsx" or "mjs" or "cjs" or "ts" or "typescript" or "tsx" => JavaScript,
            "c" or "h" or "cpp" or "c++" or "cc" or "hxx" or "hpp" => C,
            "py" or "python" or "python3" => Python,
            "go" or "golang" => Go,
            "rs" or "rust" => Rust,
            "sql" or "mysql" or "postgresql" or "psql" or "sqlite" => Sql,
            "json" or "jsonl" or "ndjson" => Json,
            "jsonc" => Json with { LineComment = "//", BlockStart = "/*", BlockEnd = "*/" },
            "yaml" or "yml" => Yaml,
            "ps1" or "powershell" or "pwsh" => PowerShell,
            "css" or "scss" => Css,
            _ => null
        };
        if (rules is null) return [];

        var result = new List<MarkdownCodeSpan>();
        var text = Prefix(source);
        var i = from;
        while (i < text.Length && retained + result.Count < MaxStyledSpans)
        {
            var start = i;
            var tone = MarkdownCodeTone.Plain;
            var ch = text[i];
            var tail = text[i..];
            if (rules.LineComment is { } line && tail.StartsWith(line, StringComparison.Ordinal))
            {
                var end = tail.IndexOf('\n');
                i = end < 0 ? text.Length : i + end;
                tone = MarkdownCodeTone.Comment;
            }
            else if (rules.BlockStart is { } open && rules.BlockEnd is { } close && tail.StartsWith(open, StringComparison.Ordinal))
            {
                var end = tail[open.Length..].IndexOf(close, StringComparison.Ordinal);
                i = end < 0 ? text.Length : i + open.Length + end + close.Length;
                tone = MarkdownCodeTone.Comment;
            }
            else if (ch == '"' || ch == '\'' && rules.SingleQuote || ch == '`' && rules.Backtick ||
                     ch == '@' && rules.Verbatim && tail.StartsWith("@\"", StringComparison.Ordinal))
            {
                var verbatim = ch == '@';
                if (verbatim) i++;
                var quote = text[i];
                var count = rules.TripleQuote && quote != '`' && i + 2 < text.Length &&
                    text[i + 1] == quote && text[i + 2] == quote ? 3 : 1;
                var delimiter = text.Slice(i, count);
                i += count;
                while (i < text.Length)
                {
                    if (!verbatim && text[i] == '\\' && i + 1 < text.Length) { i += 2; continue; }
                    if (text[i..].StartsWith(delimiter, StringComparison.Ordinal))
                    {
                        i += count;
                        if ((verbatim || rules.SqlQuotes) && i < text.Length && text[i] == quote) { i++; continue; }
                        break;
                    }
                    if (count == 1 && !verbatim && quote != '`' && text[i] == '\n') break;
                    i++;
                }
                tone = rules.Keys && NextOnLine(text, i) == ':' ? MarkdownCodeTone.Name : MarkdownCodeTone.String;
            }
            else if (char.IsAsciiDigit(ch) || ch == '-' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '.' or '_' ||
                    text[i] is '+' or '-' && text[i - 1] is 'e' or 'E')) i++;
                tone = MarkdownCodeTone.Number;
            }
            else if (char.IsLetter(ch) || ch is '_' or '$')
            {
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '$')) i++;
                if (i - start <= 40)
                {
                    var word = text[start..i].ToString();
                    tone = rules.Words.Contains(word) ? MarkdownCodeTone.Keyword :
                        rules.Types.Contains(word) ? MarkdownCodeTone.Type :
                        rules.Keys && NextOnLine(text, i) == ':' || rules.Calls && NextOnLine(text, i) == '('
                            ? MarkdownCodeTone.Name : MarkdownCodeTone.Plain;
                }
            }
            else
            {
                i++;
                if ("=+-*/<>!&|%~^".Contains(ch)) tone = MarkdownCodeTone.Operator;
                // A TypeScript checkpoint exists only where the native lexer
                // actually visits LF at top level. Multiline strings/comments
                // consume their internal LFs without passing through here.
                if (work is not null && ch == '\n')
                {
                    work.NeutralLine = i;
                    work.NeutralSpanCount = retained + result.Count;
                }
            }
            if (tone != MarkdownCodeTone.Plain) result.Add(new(start, i - start, tone));
        }
        if (work is not null) work.ScannedTo = i;
        return result;
    }

    private static char NextOnLine(ReadOnlySpan<char> text, int at)
    {
        while (at < text.Length && text[at] is ' ' or '\t') at++;
        return at < text.Length ? text[at] : '\0';
    }

    private static ReadOnlySpan<char> Prefix(string source)
    {
        var limit = Math.Min(source.Length, MaxStyledCharacters);
        if (limit < source.Length && char.IsHighSurrogate(source[limit - 1])) limit--;
        return source.AsSpan(0, limit);
    }

    private static IReadOnlyList<MarkdownCodeSpan> Shell(string source)
    {
        var result = new List<MarkdownCodeSpan>();
        var offset = 0;
        foreach (var token in ShellCommandHighlight.Tokenize(Prefix(source).ToString(), escapeControls: false))
        {
            var tone = token.Kind switch
            {
                ShellCommandTokenKind.Keyword => MarkdownCodeTone.Keyword,
                ShellCommandTokenKind.Command or ShellCommandTokenKind.Variable => MarkdownCodeTone.Name,
                ShellCommandTokenKind.Option => MarkdownCodeTone.Type,
                ShellCommandTokenKind.String => MarkdownCodeTone.String,
                ShellCommandTokenKind.Comment => MarkdownCodeTone.Comment,
                ShellCommandTokenKind.Number => MarkdownCodeTone.Number,
                ShellCommandTokenKind.Operator => MarkdownCodeTone.Operator,
                _ => MarkdownCodeTone.Plain
            };
            if (tone != MarkdownCodeTone.Plain) result.Add(new(offset, token.Text.Length, tone));
            offset += token.Text.Length;
        }
        return result;
    }

    private static IReadOnlyList<MarkdownCodeSpan> Markup(string source)
    {
        var text = Prefix(source);
        var result = new List<MarkdownCodeSpan>();
        var inTag = false;
        var nextNameIsTag = false;
        for (var i = 0; i < text.Length && result.Count < MaxStyledSpans;)
        {
            var start = i;
            var ch = text[i++];
            var tone = MarkdownCodeTone.Plain;
            if (!inTag && text[start..].StartsWith("<!--", StringComparison.Ordinal))
            {
                var close = text[(start + 4)..].IndexOf("-->", StringComparison.Ordinal);
                i = close < 0 ? text.Length : start + 4 + close + 3;
                tone = MarkdownCodeTone.Comment;
            }
            else if (!inTag && ch == '<' && i < text.Length && (char.IsLetter(text[i]) || text[i] is '/' or '!' or '?'))
            {
                inTag = nextNameIsTag = true;
                tone = MarkdownCodeTone.Operator;
            }
            else if (inTag && ch is '>' or '/' or '=' or '!' or '?')
            {
                if (ch == '>') inTag = false;
                tone = MarkdownCodeTone.Operator;
            }
            else if (inTag && ch is '"' or '\'')
            {
                while (i < text.Length && text[i++] != ch) { }
                tone = MarkdownCodeTone.String;
            }
            else if (inTag && (char.IsLetter(ch) || ch is '_' or ':'))
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or ':' or '-' or '.')) i++;
                tone = nextNameIsTag ? MarkdownCodeTone.Keyword : MarkdownCodeTone.Name;
                nextNameIsTag = false;
            }
            if (tone != MarkdownCodeTone.Plain) result.Add(new(start, i - start, tone));
        }
        return result;
    }

    private static IReadOnlyList<MarkdownCodeSpan> Diff(string source)
    {
        var text = Prefix(source);
        var result = new List<MarkdownCodeSpan>();
        for (var start = 0; start < text.Length && result.Count < MaxStyledSpans;)
        {
            var tail = text[start..];
            var newline = tail.IndexOf('\n');
            var length = newline < 0 ? tail.Length : newline;
            var tone = tail.StartsWith("+++") || tail.StartsWith("---") || tail.StartsWith("@@")
                ? MarkdownCodeTone.Type : tail[0] == '+' ? MarkdownCodeTone.Added : tail[0] == '-' ? MarkdownCodeTone.Removed : MarkdownCodeTone.Plain;
            if (length > 0 && tone != MarkdownCodeTone.Plain) result.Add(new(start, length, tone));
            start += length + 1;
        }
        return result;
    }
}
