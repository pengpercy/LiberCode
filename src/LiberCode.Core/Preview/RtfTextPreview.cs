using System.Globalization;
using System.Text;

namespace LiberCode.Core.Preview;

[Flags]
public enum DocumentTextMarks { None = 0, Bold = 1, Italic = 2, Underline = 4, Strike = 8, Superscript = 16, Subscript = 32 }
public sealed record DocumentTextRun(string Text, DocumentTextMarks Marks);
public sealed record StyledTextDocument(IReadOnlyList<DocumentTextRun> Runs);

/// <summary>Reads bounded, inert styled text from basic RTF; no field, object, or markup execution.</summary>
public static class RtfTextPreview
{
    public const int MaximumBytes = 8 * 1024 * 1024;
    private const int MaximumCharacters = 1024 * 1024;
    private const int MaximumRuns = 40_000;
    private const int MaximumDepth = 96;
    private const int MaximumFallback = 32_767;
    private const DocumentTextMarks Script = DocumentTextMarks.Superscript | DocumentTextMarks.Subscript;
    private const string C1 = "€\uFFFD‚ƒ„…†‡ˆ‰Š‹Œ\uFFFDŽ\uFFFD\uFFFD‘’“”•–—˜™š›œ\uFFFDžŸ";
    private readonly record struct State(DocumentTextMarks Marks, bool Skip, bool Hidden, bool Deleted, int UnicodeFallback);

    public static StyledTextDocument Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 7 or > MaximumBytes) throw Invalid();
        // Latin-1 provides 1:1 input byte offsets; document bytes are decoded separately.
        var source = Encoding.Latin1.GetString(bytes);
        if (!source.StartsWith("{\\rtf1", StringComparison.Ordinal) ||
            char.IsAsciiLetterOrDigit(source[6])) throw Invalid();
        var groups = new Stack<State>();
        var state = new State(DocumentTextMarks.None, false, false, false, 1);
        var style = DocumentTextMarks.None;
        var runs = new List<DocumentTextRun>();
        var text = new StringBuilder();
        var length = 0;
        var fallback = 0;
        var closed = false;

        for (var i = 0; i < source.Length;)
        {
            var c = source[i++];
            if (closed)
            {
                if (c is not (' ' or '\t' or '\r' or '\n')) throw Invalid();
                continue;
            }
            if (c == '{')
            {
                if (groups.Count >= MaximumDepth) throw Invalid();
                groups.Push(state);
                fallback = 0;
                continue;
            }
            if (c == '}')
            {
                if (!groups.TryPop(out state)) throw Invalid();
                fallback = 0;
                closed = groups.Count == 0;
                continue;
            }
            if (c != '\\')
            {
                if (c >= ' ' && c != '\u007f') Emit(Decode((byte)c));
                continue;
            }
            if (i >= source.Length) throw Invalid();
            c = source[i++];
            if (!char.IsAsciiLetter(c))
            {
                switch (c)
                {
                    case '\'':
                        if (i + 2 > source.Length || !byte.TryParse(source.AsSpan(i, 2), NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out var code)) throw Invalid();
                        i += 2;
                        Emit(Decode(code));
                        break;
                    case '*': state = state with { Skip = true }; break;
                    case '\\': case '{': case '}': Emit(c); break;
                    case '~': Emit('\u00a0'); break;
                    case '_': Emit('\u2011'); break;
                    case '-': Emit('\u00ad'); break;
                    case '\r': case '\n':
                        if (c == '\r' && i < source.Length && source[i] == '\n') i++;
                        Break();
                        break;
                    default: SkipFallback(); break;
                }
                continue;
            }
            var start = i - 1;
            while (i < source.Length && char.IsAsciiLetter(source[i])) i++;
            if (i - start > 64) throw Invalid();
            var word = source[start..i].ToLowerInvariant();
            start = i;
            if (i + 1 < source.Length && source[i] == '-' && char.IsAsciiDigit(source[i + 1])) i++;
            while (i < source.Length && char.IsAsciiDigit(source[i])) i++;
            var hasArgument = i != start;
            var argument = 1;
            if (hasArgument && (i - start > 11 || !int.TryParse(source.AsSpan(start, i - start),
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out argument))) throw Invalid();
            if (i < source.Length && source[i] == ' ') i++;
            // Even an ignored destination can hold arbitrary binary bytes.
            if (word == "bin")
            {
                if (!hasArgument || argument < 0 || argument > source.Length - i) throw Invalid();
                i += argument;
            }
            if (SkipFallback() || state.Skip) continue;
            if (IsHiddenDestination(word)) { state = state with { Skip = true }; continue; }
            switch (word)
            {
                case "ansi": break;
                case "ansicpg" when argument is 0 or 1252: break;
                case "ansicpg": case "mac": case "pc": case "pca":
                    throw new NotSupportedException("Unsupported RTF code page.");
                case "plain": state = state with { Marks = DocumentTextMarks.None, Hidden = false, Deleted = false }; break;
                case "v": state = state with { Hidden = argument != 0 }; break;
                case "deleted": state = state with { Deleted = argument != 0 }; break;
                case "b": Flag(DocumentTextMarks.Bold, argument != 0); break;
                case "i": Flag(DocumentTextMarks.Italic, argument != 0); break;
                case "strike": case "striked": Flag(DocumentTextMarks.Strike, argument != 0); break;
                case "ulnone": Flag(DocumentTextMarks.Underline, false); break;
                case "ul": case "uld": case "uldash": case "uldashd": case "uldashdd": case "uldb":
                case "ulhair": case "ulhwave": case "ulldash": case "ulth": case "ulthd": case "ulthdash":
                case "ulthdashd": case "ulthdashdd": case "ulthldash": case "ululdbwave": case "ulw": case "ulwave":
                    Flag(DocumentTextMarks.Underline, argument != 0); break;
                case "super": SetScript(DocumentTextMarks.Superscript); break;
                case "sub": SetScript(DocumentTextMarks.Subscript); break;
                case "nosupersub": SetScript(DocumentTextMarks.None); break;
                case "up": SetScript(argument == 0 ? DocumentTextMarks.None : DocumentTextMarks.Superscript); break;
                case "dn": SetScript(argument == 0 ? DocumentTextMarks.None : DocumentTextMarks.Subscript); break;
                case "uc":
                    if (!hasArgument || argument is < 0 or > MaximumFallback) throw Invalid();
                    state = state with { UnicodeFallback = argument };
                    break;
                case "u":
                    if (!hasArgument || argument is < short.MinValue or > ushort.MaxValue) throw Invalid();
                    var value = unchecked((char)argument);
                    if (value == '\u2028') Break();
                    else Emit(value);
                    fallback = state.UnicodeFallback;
                    break;
                case "line": case "par": case "page": Break(); break;
                case "tab": Emit('\t'); break;
                case "endash": Emit('\u2013'); break;
                case "emdash": Emit('\u2014'); break;
                case "bullet": Emit('\u2022'); break;
                case "lquote": Emit('\u2018'); break;
                case "rquote": Emit('\u2019'); break;
                case "ldblquote": Emit('\u201c'); break;
                case "rdblquote": Emit('\u201d'); break;
                case "enspace": Emit('\u2002'); break;
                case "emspace": Emit('\u2003'); break;
                case "qmspace": Emit('\u2005'); break;
                case "zwbo": Emit('\u200b'); break;
                case "zwnj": Emit('\u200c'); break;
                case "zwj": Emit('\u200d'); break;
                case "ltrmark": Emit('\u200e'); break;
                case "rtlmark": Emit('\u200f'); break;
            }
        }
        if (!closed) throw Invalid();
        Flush();
        return new(runs.ToArray());

        void Flag(DocumentTextMarks flag, bool enabled) => state = state with { Marks = enabled ? state.Marks | flag : state.Marks & ~flag };
        void SetScript(DocumentTextMarks value) => state = state with { Marks = (state.Marks & ~Script) | value };
        bool Visible() => !state.Skip && !state.Hidden && !state.Deleted;
        bool SkipFallback() { if (fallback == 0) return false; fallback--; return true; }
        void Emit(char value)
        {
            if (SkipFallback() || !Visible() || (char.IsControl(value) && value != '\t')) return;
            if (++length > MaximumCharacters) throw Invalid();
            if (style != state.Marks) { Flush(); style = state.Marks; }
            text.Append(value);
        }
        void Break()
        {
            if (SkipFallback() || !Visible()) return;
            if (++length > MaximumCharacters) throw Invalid();
            Flush();
            Add("\n", DocumentTextMarks.None);
        }
        void Flush()
        {
            if (text.Length == 0) return;
            for (var i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                { i++; continue; }
                if (char.IsSurrogate(text[i])) text[i] = '\uFFFD';
            }
            Add(text.ToString(), style);
            text.Clear();
        }
        void Add(string value, DocumentTextMarks marks)
        {
            if (runs.Count >= MaximumRuns) throw Invalid();
            runs.Add(new(value, marks));
        }
    }

    private static char Decode(byte value) => value is >= 0x80 and <= 0x9f ? C1[value - 0x80] : (char)value;
    private static InvalidDataException Invalid() => new("Malformed or oversized RTF preview.");
    private static bool IsHiddenDestination(string word) => word is "fonttbl" or "colortbl" or "stylesheet" or "info" or
        "pict" or "object" or "objdata" or "objclass" or "fldinst" or "filetbl" or "fontfile" or "datastore" or "themedata" or
        "listtable" or "listoverridetable" or "latentstyles" or "annotation" or "footnote" or "shp" or "shpinst" or "shprslt" or
        "sp" or "nonesttables" or "header" or "headerl" or "headerr" or "headerf" or "footer" or "footerl" or "footerr" or "footerf";
}
