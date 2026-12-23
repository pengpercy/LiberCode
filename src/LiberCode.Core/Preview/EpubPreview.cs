using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

[Flags]
public enum EpubTextStyle { None = 0, Bold = 1, Italic = 2, Underline = 4, Strike = 8, Monospace = 16 }

public enum EpubBlockKind { Paragraph, Heading, Preformatted, ListItem }

public sealed record EpubTextRun(string Text, EpubTextStyle Style);
public sealed record EpubBlockPreview(EpubBlockKind Kind, IReadOnlyList<EpubTextRun> Runs, int? ListNumber = null)
{
    public string Text => string.Concat(Runs.Select(run => run.Text));
}
public sealed record EpubChapterPreview(string Title, string Text, IReadOnlyList<EpubBlockPreview> Blocks)
{
    public IReadOnlyList<DocxEmbeddedPngPreview> Images { get; init; } = [];
    public bool HasOmittedImages { get; init; }
}
public sealed record EpubBookPreview(IReadOnlyList<EpubChapterPreview> Chapters, bool Truncated);

/// <summary>Bounded, data-only EPUB spine preview. Never opens URLs, extracts ZIP files or renders markup; only explicitly declared bounded canonical PNGs enter the native image projection.</summary>
public static class EpubPreviewReader
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    public const int MaximumChapterBytes = 512 * 1024;
    public const int MaximumChapters = 48;
    private const int MaximumMetadataBytes = 128 * 1024;
    private const int MaximumMarkupBytes = 4 * 1024 * 1024;
    private const int MaximumRenderedCharacters = 1 * 1024 * 1024;
    private const int MaximumChapterCharacters = 128 * 1024;
    private const int MaximumEntries = 2048;
    private const int MaximumXmlDepth = 56;
    private const int MaximumXmlNodes = 32_768;
    private const int MaximumTitle = 120;
    private const string ContainerNs = "urn:oasis:names:tc:opendocument:xmlns:container";
    private const string OpfNs = "http://www.idpf.org/2007/opf";
    private const string XhtmlNs = "http://www.w3.org/1999/xhtml";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static EpubBookPreview Read(Stream input, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        token.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek) throw InvalidBook();
        var length = input.Length;
        if (length is < 22 or > MaximumArchiveBytes) throw InvalidBook();
        // All text and optional image admission share one bounded immutable
        // byte snapshot, never reopen a file or follow an external reference.
        var snapshot = new byte[checked((int)length)];
        input.Position = 0;
        for (var offset = 0; offset < snapshot.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(snapshot.AsSpan(offset, Math.Min(32 * 1024, snapshot.Length - offset)));
            if (count == 0) throw InvalidBook();
            offset += count;
        }
        if (input.ReadByte() != -1) throw InvalidBook();
        using var snapshotStream = new MemoryStream(snapshot, writable: false);
        VerifyZipDirectory(snapshotStream, token);
        snapshotStream.Position = 0;

        try
        {
            using var archive = new ZipArchive(snapshotStream, ZipArchiveMode.Read, leaveOpen: true);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                var directory = entry.FullName.EndsWith('/');
                var spelling = directory ? entry.FullName[..^1] : entry.FullName;
                if (!CanonicalEntryName(spelling) || !entries.TryAdd(entry.FullName, entry)) throw InvalidBook();
            }
            // Never attempt to decrypt a book or open an external license.
            if (entries.ContainsKey("META-INF/license.lcpl") || entries.ContainsKey("META-INF/encryption.xml"))
                throw InvalidBook();

            var containerBytes = ReadEntry(Find(entries, "META-INF/container.xml"), MaximumMetadataBytes, token);
            var container = Tree(containerBytes, chapter: false, token);
            var rootfiles = RequireElement(container, "container", ContainerNs).Elements()
                .FirstOrDefault(node => Is(node, "rootfiles", ContainerNs));
            var rootfile = rootfiles?.Elements().FirstOrDefault(node => Is(node, "rootfile", ContainerNs));
            var packagePath = ResolveArchivePath("", (string?)rootfile?.Attribute("full-path"));
            if (packagePath is null) throw InvalidBook();
            var packageBytes = ReadEntry(Find(entries, packagePath), MaximumMetadataBytes, token);
            var package = RequireElement(Tree(packageBytes, chapter: false, token), "package", OpfNs);
            var manifest = package.Elements().FirstOrDefault(node => Is(node, "manifest", OpfNs)) ?? throw InvalidBook();
            var spine = package.Elements().FirstOrDefault(node => Is(node, "spine", OpfNs)) ?? throw InvalidBook();
            var catalog = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var item in manifest.Elements().Where(item => Is(item, "item", OpfNs)))
            {
                var id = (string?)item.Attribute("id");
                if (id is not { Length: > 0 and <= 256 } || id.Any(char.IsWhiteSpace) || !catalog.TryAdd(id, item))
                    throw InvalidBook();
            }

            // Ambiguous base declarations in the container or chapter document
            // never admit an image. Existing inert chapter text is unchanged.
            var embedded = (string?)rootfile?.Attribute("full-path") != packagePath ||
                container.Elements().Count(node => Is(node, "rootfiles", ContainerNs)) != 1 ||
                rootfiles?.Elements().Count(node => Is(node, "rootfile", ContainerNs)) != 1 ||
                package.Elements().Count(node => Is(node, "manifest", OpfNs)) != 1 ||
                package.Elements().Count(node => Is(node, "spine", OpfNs)) != 1 ||
                container.DescendantsAndSelf().Any(node => node.Attribute(XNamespace.Xml + "base") is not null)
                ? null : new EpubEmbeddedPngs(snapshot, package, manifest, packagePath, containerBytes, packageBytes, token);
            var entriesOpened = 0L;
            var displayed = 0;
            var limited = false;
            var chapters = new List<EpubChapterPreview>();
            foreach (var reference in spine.Elements().Where(item => Is(item, "itemref", OpfNs)))
            {
                token.ThrowIfCancellationRequested();
                if (chapters.Count == MaximumChapters || displayed == MaximumRenderedCharacters)
                {
                    limited = true;
                    break;
                }
                var id = (string?)reference.Attribute("idref");
                if (id is null || !catalog.TryGetValue(id, out var item)) throw InvalidBook();
                if ((string?)item.Attribute("media-type") is not ("application/xhtml+xml" or "text/html"))
                {
                    limited = true;
                    continue;
                }
                var path = ResolveArchivePath(packagePath, (string?)item.Attribute("href"));
                if (path is null)
                {
                    limited = true;
                    continue; // Remote or unsafe references are not opened.
                }
                var entry = Find(entries, path);
                if (entry.Length > MaximumChapterBytes || entriesOpened + entry.Length > MaximumMarkupBytes)
                {
                    limited = true;
                    continue;
                }

                var source = ReadEntry(entry, MaximumChapterBytes, token);
                entriesOpened += source.Length;
                var html = RequireElement(Tree(source, chapter: true, token), "html", XhtmlNs);
                var head = html.Elements().FirstOrDefault(node => Is(node, "head", XhtmlNs));
                var heading = head?.Elements().FirstOrDefault(node => Is(node, "title", XhtmlNs));
                var title = heading is null ? "" : string.Concat(heading.Nodes().OfType<XText>().Select(node => node.Value)).Trim();
                if (title.Length > MaximumTitle)
                {
                    var cut = MaximumTitle;
                    if (char.IsHighSurrogate(title[cut - 1])) cut--;
                    title = title[..cut];
                }
                var body = html.Elements().FirstOrDefault(node => Is(node, "body", XhtmlNs)) ?? throw InvalidBook();
                var text = new NativeText(Math.Min(MaximumChapterCharacters, MaximumRenderedCharacters - displayed));
                text.Walk(body.Nodes(), EpubTextStyle.None);
                var blocks = text.Finish();
                limited |= text.Truncated;
                var visible = string.Join("\n\n", blocks.Select(block => block.ListNumber is { } number
                    ? FormattableString.Invariant($"{number}. {block.Text}") : block.Text));
                displayed += Math.Min(MaximumRenderedCharacters - displayed, visible.Length);
                var images = embedded?.ReadChapter(body, item, path, source);
                chapters.Add(new(title, visible, blocks)
                {
                    Images = images?.Images ?? [],
                    HasOmittedImages = images?.Omitted == true
                });
            }

            if (chapters.Count == 0) throw InvalidBook();
            return new(chapters.AsReadOnly(), limited);
        }
        catch (Exception ex) when (ex is XmlException or UriFormatException or ArgumentException)
        {
            throw InvalidBook();
        }
    }

    private static bool Is(XElement element, string name, string ns) =>
        element.Name.LocalName == name && (element.Name.NamespaceName.Length == 0 || element.Name.NamespaceName == ns);
    private static XElement RequireElement(XElement element, string name, string ns) =>
        Is(element, name, ns) ? element : throw InvalidBook();
    private static ZipArchiveEntry Find(Dictionary<string, ZipArchiveEntry> entries, string path) =>
        entries.TryGetValue(path, out var entry) ? entry : throw InvalidBook();

    private static bool CanonicalEntryName(string path) => path is { Length: > 0 and <= 1024 } &&
        !path.Any(c => char.IsControl(c) || c is '\\' or ':') &&
        path.Split('/').All(segment => segment.Length > 0 && segment is not ("." or ".."));

    internal static string? ResolveArchivePath(string owner, string? href)
    {
        if (href is not { Length: > 0 and <= 1024 } || href.Any(c => char.IsControl(c) || c is '#' or '?' or '\\' or ':'))
            return null;
        var path = Uri.UnescapeDataString(href);
        if (path.Length == 0 || path.StartsWith('/') || path.Any(c => char.IsControl(c) || c is '\\' or ':'))
            return null;
        var segments = owner.LastIndexOf('/') is var slash && slash >= 0 ? owner[..slash].Split('/').ToList() : [];
        foreach (var part in path.Split('/'))
        {
            if (part.Length == 0) return null;
            if (part == ".") continue;
            if (part == "..")
            {
                if (segments.Count == 0) return null;
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(part);
        }
        var result = string.Join('/', segments);
        return CanonicalEntryName(result) ? result : null;
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int maximum, CancellationToken token)
    {
        if (entry.Length is <= 0 || entry.Length > maximum) throw InvalidBook();
        var data = new byte[(int)entry.Length];
        using var source = entry.Open();
        var offset = 0;
        while (offset != data.Length)
        {
            token.ThrowIfCancellationRequested();
            var size = source.Read(data.AsSpan(offset, Math.Min(8192, data.Length - offset)));
            if (size == 0) throw InvalidBook();
            offset += size;
        }
        if (source.ReadByte() != -1) throw InvalidBook();
        return data;
    }

    private static XElement Tree(byte[] bytes, bool chapter, CancellationToken token)
    {
        var source = StrictUtf8.GetString(bytes);
        if (source.StartsWith('\uFEFF')) source = source[1..];
        if (chapter) source = NormalizeXhtml(source, token);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumChapterBytes * 3,
            MaxCharactersFromEntities = 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };
        using var bounded = XmlReader.Create(new StringReader(source), settings);
        var count = 0;
        while (bounded.Read())
        {
            token.ThrowIfCancellationRequested();
            if (bounded.Depth >= MaximumXmlDepth || ++count > MaximumXmlNodes) throw InvalidBook();
        }
        using var reader = XmlReader.Create(new StringReader(source), settings);
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }

    // Only standard, exact declarations are ignored; internal subsets or
    // arbitrary external identifiers are rejected, never resolved. Decode
    // legacy HTML names to numeric XML entities without touching CDATA.
    private static string NormalizeXhtml(string source, CancellationToken token)
    {
        var result = new StringBuilder(source.Length);
        var inTag = false;
        var rootStarted = false;
        var foundDoctype = false;
        var quote = '\0';
        for (var index = 0; index < source.Length;)
        {
            if ((index & 1023) == 0) token.ThrowIfCancellationRequested();
            var rest = source.AsSpan(index);
            if (quote != '\0' && rest[0] == '<') throw InvalidBook();
            var end = rest.StartsWith("<![CDATA[", StringComparison.Ordinal) ? "]]>" :
                rest.StartsWith("<!--", StringComparison.Ordinal) ? "-->" :
                rest.StartsWith("<?", StringComparison.Ordinal) ? "?>" : null;
            if (end is not null)
            {
                var afterOpen = end == "]]>" ? 9 : end == "-->" ? 4 : 2;
                var close = source.IndexOf(end, index + afterOpen, StringComparison.Ordinal);
                if (close < 0) throw InvalidBook();
                if (end == "]]>") result.Append(source, index, close + end.Length - index);
                index = close + end.Length;
                continue;
            }
            if (rest.StartsWith("<!DOCTYPE", StringComparison.Ordinal))
            {
                var closing = rest.IndexOf('>');
                if (rootStarted || foundDoctype || closing < 0 || closing > 160 || !SafeLegacyDoctype(rest[..(closing + 1)]))
                    throw InvalidBook();
                foundDoctype = true;
                index += closing + 1;
                continue;
            }
            if (rest.StartsWith("<!", StringComparison.Ordinal)) throw InvalidBook();
            if (rest[0] == '&')
            {
                var length = rest[..Math.Min(40, rest.Length)].IndexOf(';');
                if (length > 1 && char.IsAsciiLetter(rest[1]))
                {
                    var entity = rest[..(length + 1)].ToString();
                    if (entity is not ("&amp;" or "&lt;" or "&gt;" or "&quot;" or "&apos;"))
                    {
                        var decoded = entity == "&NotEqualTilde;" ? "≂̸" : WebUtility.HtmlDecode(entity);
                        if (decoded == entity) throw InvalidBook();
                        foreach (var rune in decoded.EnumerateRunes())
                            result.Append("&#").Append(rune.Value.ToString(CultureInfo.InvariantCulture)).Append(';');
                        index += entity.Length;
                        continue;
                    }
                }
            }
            var character = rest[0];
            if (quote != '\0')
            {
                if (character == quote) quote = '\0';
            }
            else if (character == '<') inTag = rootStarted = true;
            else if (character == '>') inTag = false;
            else if (inTag && character is '\x22' or '\x27') quote = character;
            result.Append(character);
            index++;
        }
        return result.ToString();
    }

    private static bool SafeLegacyDoctype(ReadOnlySpan<char> value) => value.SequenceEqual("<!DOCTYPE html>") ||
        value.SequenceEqual("<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">");

    private static InvalidDataException InvalidBook() => new("Unsupported or malformed local EPUB preview.");

    // Count actual central-directory records before ZipArchive allocates entries.
    private static void VerifyZipDirectory(Stream input, CancellationToken token)
    {
        const int footerSize = 22;
        var length = input.Length;
        var tail = new byte[(int)Math.Min(length, footerSize + ushort.MaxValue)];
        input.Position = length - tail.Length;
        input.ReadExactly(tail);
        Span<byte> header = stackalloc byte[46];
        for (var i = tail.Length - footerSize; i >= 0; i--)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var footer = tail.AsSpan(i);
            if (BinaryPrimitives.ReadUInt32LittleEndian(footer) != 0x06054b50 ||
                footer.Length != footerSize + BinaryPrimitives.ReadUInt16LittleEndian(footer[20..])) continue;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(footer[10..]);
            var bytes = BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
            if (count is 0 or > MaximumEntries || bytes < count * 46L ||
                BinaryPrimitives.ReadUInt16LittleEndian(footer[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(footer[6..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(footer[8..]) != count ||
                (long)offset + bytes != length - footer.Length) throw InvalidBook();

            input.Position = offset;
            var end = (long)offset + bytes;
            for (var entry = 0; entry < count; entry++)
            {
                token.ThrowIfCancellationRequested();
                if (end - input.Position < header.Length) throw InvalidBook();
                input.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014b50 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(header[34..]) != 0)
                    throw InvalidBook();
                var extra = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) +
                    BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) +
                    BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
                if (extra > end - input.Position) throw InvalidBook();
                input.Position += extra;
            }
            if (input.Position != end) throw InvalidBook();
            return;
        }
        throw InvalidBook();
    }

    private sealed class NativeText(int maximum)
    {
        private readonly List<EpubBlockPreview> _blocks = [];
        private readonly List<(StringBuilder Text, EpubTextStyle Style)> _runs = [];
        private EpubBlockKind _kind;
        private int? _number;
        private int _used;
        private int _blockLength;
        private bool _needSpace;
        private EpubTextStyle _spaceStyle;
        internal bool Truncated { get; private set; }

        internal void Walk(IEnumerable<XNode> nodes, EpubTextStyle style)
        {
            foreach (var node in nodes)
            {
                if (Truncated) return;
                if (node is XText text)
                {
                    Add(text.Value, style);
                    continue;
                }
                if (node is not XElement element || element.Name.NamespaceName is not ("" or XhtmlNs) ||
                    element.Attribute("hidden") is not null || (string?)element.Attribute("aria-hidden") == "true") continue;
                var name = element.Name.LocalName.ToLowerInvariant();
                var childStyle = style | (name switch
                {
                    "strong" or "b" => EpubTextStyle.Bold,
                    "em" or "i" => EpubTextStyle.Italic,
                    "s" or "strike" or "del" => EpubTextStyle.Strike,
                    "u" => EpubTextStyle.Underline,
                    "pre" or "code" or "tt" or "kbd" or "samp" => EpubTextStyle.Monospace,
                    _ => EpubTextStyle.None
                });
                switch (name)
                {
                    case "script": case "style": case "link": case "iframe": case "frame": case "frameset":
                    case "object": case "embed": case "applet": case "template": case "img": case "picture":
                    case "source": case "audio": case "video": case "track": case "form": case "textarea":
                    case "select": case "button": case "input": case "svg": case "math": case "canvas":
                    case "base": case "meta": case "head": case "noscript":
                        break; // No associated bytes, fallback content, URL or markup enter the model.
                    case "br":
                        _needSpace = false;
                        if (_blockLength > 0) Append("\n", style);
                        break;
                    case "h1": case "h2": case "h3": case "h4": case "h5": case "h6":
                        Block(element, EpubBlockKind.Heading, childStyle | EpubTextStyle.Bold);
                        break;
                    case "p": case "blockquote":
                        Block(element, EpubBlockKind.Paragraph, childStyle);
                        break;
                    case "pre":
                        Block(element, EpubBlockKind.Preformatted, childStyle);
                        break;
                    case "ol": case "ul":
                        Flush();
                        var items = element.Elements().Where(item => Is(item, "li", XhtmlNs) &&
                            item.Attribute("hidden") is null && (string?)item.Attribute("aria-hidden") != "true").ToArray();
                        var reversed = element.Attribute("reversed") is not null;
                        var next = Number(element, "start") ?? (reversed ? items.Length : 1);
                        foreach (var item in items)
                        {
                            if (Truncated) break;
                            var number = Number(item, "value") ?? next;
                            Block(item, EpubBlockKind.ListItem, childStyle, name == "ol" ? number : null);
                            next = Math.Clamp(number + (reversed ? -1 : 1), -100_000, 100_000);
                        }
                        break;
                    default:
                        // Includes links: keep only visible text, never href, src, title, or events.
                        Walk(element.Nodes(), childStyle);
                        break;
                }
            }
        }

        private static int? Number(XElement node, string key) =>
            int.TryParse((string?)node.Attribute(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? Math.Clamp(value, -100_000, 100_000) : null;

        private void Block(XElement element, EpubBlockKind kind, EpubTextStyle style, int? number = null)
        {
            Flush();
            var saved = (_kind, _number);
            (_kind, _number) = (kind, number);
            Walk(element.Nodes(), style);
            Flush();
            (_kind, _number) = saved;
        }

        private void Add(string value, EpubTextStyle style)
        {
            if (_kind == EpubBlockKind.Preformatted)
            {
                Append(value.AsSpan(), style);
                return;
            }
            for (var cursor = 0; cursor < value.Length && !Truncated;)
            {
                var first = cursor;
                var whitespace = IsSpace(value[cursor++]);
                while (cursor < value.Length && IsSpace(value[cursor]) == whitespace) cursor++;
                if (whitespace)
                {
                    if (!_needSpace) _spaceStyle = style;
                    _needSpace = _blockLength != 0;
                    continue;
                }
                if (_needSpace) Append(" ", _spaceStyle);
                _needSpace = false;
                Append(value.AsSpan(first, cursor - first), style);
            }
        }

        private static bool IsSpace(char value) => value is ' ' or '\r' or '\n' or '\t' or '\f';

        private void Append(ReadOnlySpan<char> value, EpubTextStyle style)
        {
            var available = maximum - _used - _blockLength - Overhead();
            var take = Math.Min(Math.Max(0, available), value.Length);
            if (take < value.Length)
            {
                Truncated = true;
                if (take > 0 && char.IsHighSurrogate(value[take - 1])) take--;
            }
            if (take <= 0) return;
            if (_runs.Count == 0 || _runs[^1].Style != style) _runs.Add((new StringBuilder(), style));
            _runs[^1].Text.Append(value[..take]);
            _blockLength += take;
        }

        private int Overhead() => (_blocks.Count == 0 ? 0 : 2) +
            (_number is { } value ? value.ToString(CultureInfo.InvariantCulture).Length + 2 : 0);

        private void Flush()
        {
            if (_blockLength != 0)
            {
                _used += _blockLength + Overhead();
                _blocks.Add(new(_kind, Array.AsReadOnly(_runs.Select(run => new EpubTextRun(run.Text.ToString(), run.Style)).ToArray()), _number));
            }
            _runs.Clear();
            _blockLength = 0;
            _needSpace = false;
        }

        internal IReadOnlyList<EpubBlockPreview> Finish()
        {
            Flush();
            return _blocks.AsReadOnly();
        }
    }
}
