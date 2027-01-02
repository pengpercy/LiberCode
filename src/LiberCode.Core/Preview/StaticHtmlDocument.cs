using System.Globalization;
using System.Net;
using System.Text;

namespace LiberCode.Core.Preview;

public abstract record StaticHtmlBlock;
public sealed record StaticHtmlTable(IReadOnlyList<IReadOnlyList<string>> Rows) : StaticHtmlBlock;
public sealed record StaticHtmlOrderedList(IReadOnlyList<string> Items) : StaticHtmlBlock;
public sealed record StaticHtmlText(string Text) : StaticHtmlBlock;
public sealed record StaticHtmlHeading(string Text) : StaticHtmlBlock;
public sealed record StaticHtmlPng(DocxEmbeddedPngPreview Image) : StaticHtmlBlock;

/// <summary>Recognizes only a bounded, narrow static fragment. No DOM, browser, URI,
/// CSS, resource loading, or active markup; unsupported or malformed input stays source.</summary>
public sealed record StaticHtmlDocument(IReadOnlyList<StaticHtmlBlock> Blocks)
{
    public const int MaximumCharacters = 64 * 1024;

    public static StaticHtmlDocument? Parse(string source)
    {
        if (source.Length is 0 or > MaximumCharacters) return null;
        if (ParseStandaloneHeading(source) is { } heading)
            return new(Array.AsReadOnly<StaticHtmlBlock>([heading]));
        var reader = new Reader(source);
        return reader.Parse();
    }

    // A separate, literal H1-only subset. Do not extend the table/list grammar
    // or decode an entity, attribute, nested tag, resource or surrounding markup.
    private static StaticHtmlHeading? ParseStandaloneHeading(string source)
    {
        const string opening = "<h1>", closing = "</h1>";
        if (source.Length <= opening.Length + closing.Length ||
            source.Length > opening.Length + closing.Length + 512 ||
            !source.StartsWith(opening, StringComparison.Ordinal) ||
            !source.EndsWith(closing, StringComparison.Ordinal))
            return null;
        var label = source.AsSpan(opening.Length, source.Length - opening.Length - closing.Length);
        if (char.IsWhiteSpace(label[0]) || char.IsWhiteSpace(label[^1]) || label.IndexOfAny('<', '>', '&') >= 0)
            return null;
        var remaining = label;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != System.Buffers.OperationStatus.Done ||
                rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or
                    UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                return null;
            remaining = remaining[consumed..];
        }
        return new(label.ToString());
    }

    // The notebook plot admits only one exact literal, attr-free table
    // of plain cells. Do not use Parse: it deliberately skips active regions
    // and decodes text entities for a separate inert document projection.
    internal static bool IsNotebookPlotTable(string source)
    {
        if (source.Length is 0 or > MaximumCharacters) return false;
        var position = 0;
        var rows = 0;
        var columns = 0;
        var cells = 0;
        if (!Take("<table>")) return false;
        while (Take("<tr>"))
        {
            if (++rows > 32) return false;
            var row = 0;
            while (Take("<td>"))
            {
                if (++row > 12 || ++cells > 256) return false;
                var end = source.IndexOf('<', position);
                if (end < 0 || end - position > 512) return false;
                var caption = source.AsSpan(position, end - position);
                if (caption.Contains('&')) return false;
                while (!caption.IsEmpty)
                {
                    if (Rune.DecodeFromUtf16(caption, out var rune, out var consumed) != System.Buffers.OperationStatus.Done ||
                        rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is
                            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                        return false;
                    caption = caption[consumed..];
                }
                position = end;
                if (!Take("</td>")) return false;
            }
            if (row == 0 || columns != 0 && row != columns || !Take("</tr>")) return false;
            columns = row;
        }
        return rows != 0 && Take("</table>") && position == source.Length;

        bool Take(string literal)
        {
            if (!source.AsSpan(position).StartsWith(literal, StringComparison.Ordinal)) return false;
            position += literal.Length;
            return true;
        }
    }

    private sealed record Tag(string Name, Dictionary<string, string> Attributes, bool Closing);

    private sealed class Reader(string source)
    {
        private const int MaximumPngAttempts = 2;
        private const int MaximumPngOutput = 64 * 1024;
        private const int MaximumPngPixels = 1024 * 1024;
        private const string LiteralPngPrefix = "data:image/png;base64,";
        private int _position, _tags, _cells, _pngAttempts;
        private int _pngOutputLeft = MaximumPngOutput, _pngPixelsLeft = MaximumPngPixels;
        private readonly List<StaticHtmlBlock> _blocks = [];

        internal StaticHtmlDocument? Parse()
        {
            while (true)
            {
                Space();
                if (_position == source.Length)
                    return _blocks.Any(b => b is StaticHtmlTable)
                        ? new(Array.AsReadOnly(_blocks.ToArray())) : null;
                if (_blocks.Count >= 16 || ReadTag() is not { Closing: false } tag) return null;
                switch (tag.Name)
                {
                    case "table":
                        if (tag.Attributes.Count != 0 || !ReadTable()) return null;
                        break;
                    case "ol":
                        if (!ReadList(tag)) return null;
                        break;
                    case "a":
                        if (!Only(tag, "href") || !ReadText("a", out var label)) return null;
                        _blocks.Add(new StaticHtmlText(label));
                        break;
                    case "script":
                    case "style":
                    case "iframe":
                        // Raw regions are never projected. Require the exact closing
                        // tag; malformed/nested/ambiguous regions fall back to source.
                        if (tag.Name == "script" && !Only(tag, "src", "type") ||
                            tag.Name == "style" && !Only(tag, "type") ||
                            tag.Name == "iframe" && !Only(tag, "src")) return null;
                        var closing = "</" + tag.Name + ">";
                        var end = source.IndexOf(closing, _position, StringComparison.OrdinalIgnoreCase);
                        if (end < 0 || source.AsSpan(_position, end - _position).Contains('<')) return null;
                        _position = end + closing.Length;
                        break;
                    case "img":
                        // All ordinary resource-bearing images stay inert. A single
                        // literal src attribute may carry bounded cached PNG pixels.
                        // No URI parsing, entity decoding, CSS, or resource loading.
                        if (!Only(tag, "src", "alt", "width", "height", "onerror")) return null;
                        ReadLiteralPng(tag);
                        break;
                    default:
                        return null;
                }
            }
        }

        private void ReadLiteralPng(Tag tag)
        {
            if (tag.Attributes.Count != 1 || !tag.Attributes.TryGetValue("src", out var value) ||
                !value.StartsWith(LiteralPngPrefix, StringComparison.Ordinal) ||
                ++_pngAttempts > MaximumPngAttempts || _pngPixelsLeft <= 0 || _pngOutputLeft <= 0) return;

            // ReadTag already bounds every raw attribute to 4096 characters.
            // Permit only ASCII CR/LF wrapping, then require canonical base64,
            // including padding and trailing bits. Never HTML-decode this value.
            var encoded = new StringBuilder(value.Length - LiteralPngPrefix.Length);
            foreach (var c in value.AsSpan(LiteralPngPrefix.Length))
            {
                if (c is '\r' or '\n') continue;
                if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '/' or '=')) return;
                encoded.Append(c);
            }
            if (encoded.Length == 0 || encoded.Length % 4 != 0) return;
            var base64 = encoded.ToString();
            var bytes = new byte[base64.Length / 4 * 3];
            if (!Convert.TryFromBase64String(base64, bytes, out var written) ||
                !base64.AsSpan().SequenceEqual(Convert.ToBase64String(bytes, 0, written).AsSpan()) ||
                !DocxEmbeddedPngs.TrySanitize(bytes.AsSpan(0, written), _pngPixelsLeft, _pngOutputLeft,
                    CancellationToken.None, out var canonical, out var width, out var height)) return;
            _pngOutputLeft -= canonical.Length;
            _pngPixelsLeft -= width * height;
            _blocks.Add(new StaticHtmlPng(new(canonical, width, height)));
        }

        private bool ReadTable()
        {
            var rows = new List<IReadOnlyList<string>>();
            string? section = null;
            var columns = 0;
            while (true)
            {
                Space();
                if (ReadTag() is not { Attributes.Count: 0 } tag) return false;
                if (tag.Closing && tag.Name == "table" && section is null)
                {
                    if (rows.Count == 0) return false;
                    _blocks.Add(new StaticHtmlTable(Array.AsReadOnly(rows.ToArray())));
                    return true;
                }
                if (!tag.Closing && section is null && tag.Name is "thead" or "tbody" or "tfoot")
                {
                    section = tag.Name;
                    continue;
                }
                if (tag.Closing && section == tag.Name)
                {
                    section = null;
                    continue;
                }
                if (tag.Closing || tag.Name != "tr" || rows.Count >= 32) return false;
                var row = new List<string>();
                while (true)
                {
                    Space();
                    if (ReadTag() is not { Attributes.Count: 0 } cell) return false;
                    if (cell.Closing && cell.Name == "tr") break;
                    if (cell.Closing || cell.Name is not ("td" or "th") || row.Count >= 12 ||
                        ++_cells > 256 || !ReadText(cell.Name, out var text)) return false;
                    row.Add(text);
                }
                if (row.Count == 0 || (columns != 0 && columns != row.Count)) return false;
                columns = row.Count;
                rows.Add(Array.AsReadOnly(row.ToArray()));
            }
        }

        private bool ReadList(Tag tag)
        {
            if (!Only(tag, "start", "reversed", "type")) return false;
            if (tag.Attributes.TryGetValue("reversed", out var reverse) && reverse is not ("" or "reversed")) return false;
            var step = tag.Attributes.ContainsKey("reversed") ? -1 : 1;
            var type = tag.Attributes.GetValueOrDefault("type", "1");
            if (type is not ("1" or "i" or "I")) return false;
            if (!Number(tag, "start", 1, out var number)) return false;
            // Reversed without an explicit start needs whole-list counting; unsupported.
            if (step < 0 && !tag.Attributes.ContainsKey("start")) return false;
            var items = new List<string>();
            while (true)
            {
                Space();
                if (ReadTag() is not { } item) return false;
                if (item.Closing && item.Name == "ol")
                {
                    if (items.Count == 0) return false;
                    _blocks.Add(new StaticHtmlOrderedList(Array.AsReadOnly(items.ToArray())));
                    return true;
                }
                if (item.Closing || item.Name != "li" || items.Count >= 32 || !Only(item, "value") ||
                    !Number(item, "value", number, out number) || !ReadText("li", out var text)) return false;
                var marker = type == "1" ? number.ToString(CultureInfo.InvariantCulture) : Roman(number);
                if (type == "i") marker = marker.ToLowerInvariant();
                items.Add(marker + ". " + text);
                number += step;
            }
        }

        private static bool Number(Tag tag, string name, int fallback, out int value)
        {
            value = fallback;
            if (tag.Attributes.TryGetValue(name, out var raw) &&
                !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value)) return false;
            return value is >= 1 and <= 3999;
        }

        private static string Roman(int number)
        {
            var result = new System.Text.StringBuilder(16);
            foreach (var (value, glyph) in new (int, string)[]
                     { (1000,"M"),(900,"CM"),(500,"D"),(400,"CD"),(100,"C"),(90,"XC"),(50,"L"),(40,"XL"),
                       (10,"X"),(9,"IX"),(5,"V"),(4,"IV"),(1,"I") })
                while (number >= value) { result.Append(glyph); number -= value; }
            return result.ToString();
        }

        private bool ReadText(string name, out string text)
        {
            text = "";
            var end = source.IndexOf('<', _position);
            if (end < 0 || end - _position > 1024) return false;
            var decoded = WebUtility.HtmlDecode(source[_position..end]);
            if (decoded.Length > 512 || decoded.EnumerateRunes().Any(r =>
                Rune.GetUnicodeCategory(r) == UnicodeCategory.Format ||
                Rune.IsControl(r) && !Rune.IsWhiteSpace(r))) return false;
            // Decode exactly once, into plain native TextBlock data; no markup pass.
            text = string.Join(' ', decoded.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            _position = end;
            return ReadTag() is { Closing: true } close && close.Name == name;
        }

        private Tag? ReadTag()
        {
            if (++_tags > 1024 || !Take('<')) return null;
            var closing = Take('/');
            var name = ReadName();
            if (name is null) return null;
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            while (true)
            {
                var before = _position;
                Space();
                if (Take('>')) return new(name, attrs, closing);
                if (closing || before == _position || attrs.Count >= 8 || ReadName() is not { } attr) return null;
                Space();
                if (!Take('=')) return null;
                Space();
                if (_position >= source.Length || source[_position] is not ('\'' or '"')) return null;
                var quote = source[_position++];
                var end = source.IndexOf(quote, _position);
                if (end < 0 || end - _position > 4096 || source.AsSpan(_position, end - _position).Contains('<') ||
                    !attrs.TryAdd(attr, source[_position..end])) return null;
                _position = end + 1;
            }
        }

        private string? ReadName()
        {
            var start = _position;
            while (_position < source.Length && char.IsAsciiLetterOrDigit(source[_position])) _position++;
            return _position == start || _position - start > 32 ? null : source[start.._position].ToLowerInvariant();
        }

        private void Space() { while (_position < source.Length && char.IsWhiteSpace(source[_position])) _position++; }
        private bool Take(char c) { if (_position >= source.Length || source[_position] != c) return false; _position++; return true; }
        private static bool Only(Tag tag, params string[] keys) => tag.Attributes.Keys.All(key => keys.Contains(key, StringComparer.Ordinal));
    }
}
