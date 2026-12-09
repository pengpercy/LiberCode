using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public sealed record OdpPagePreview(string? Title, IReadOnlyList<string> Paragraphs);
public sealed record OdpPresentationPreview(IReadOnlyList<OdpPagePreview> Pages);

/// <summary>Read-only, bounded native presentation text. Never opens links or extracts files.</summary>
public static class OdpPreviewReader
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    public const int MaximumPartBytes = 4 * 1024 * 1024;
    public const int MaximumPages = 500;
    private const int MaximumEntries = 4096, MaximumDepth = 64, MaximumParagraphs = 4000;
    private const int MaximumParagraphChars = 16 * 1024, MaximumDisplayChars = 512 * 1024;
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    public static OdpPresentationPreview Read(Stream input, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        token.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek || input.Length is < 22 or > MaximumArchiveBytes) throw Invalid();
        var entries = ValidateDirectory(input, token);
        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count != entries) throw Invalid();
        var styles = ReadPart(archive, "styles.xml", optional: true, token);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        if (styles is not null)
        {
            if (styles.Name != Office + "document-styles") throw Invalid();
            foreach (var layer in styles.Elements(Office + "master-styles")
                .Descendants(Draw + "layer-set").Elements(Draw + "layer"))
            {
                if (((string?)layer.Attribute(Draw + "display"))?.Trim() is "none" or "printer" &&
                    (string?)layer.Attribute(Draw + "name") is { Length: > 0 } name)
                    hidden.Add(name);
            }
        }

        var document = ReadPart(archive, "content.xml", optional: false, token);
        if (document?.Name != Office + "document-content") throw Invalid();
        var sources = document.Elements(Office + "body").Elements(Office + "presentation").Take(2).ToArray();
        if (sources.Length != 1) throw Invalid();
        var pages = new List<OdpPagePreview>();
        var paragraphCount = 0;
        var characterCount = 0;
        foreach (var page in sources[0].Elements(Draw + "page"))
        {
            token.ThrowIfCancellationRequested();
            if (pages.Count >= MaximumPages) throw Invalid();
            var title = (string?)page.Attribute(Draw + "name");
            if (title?.Length > 128) throw Invalid();
            var paragraphs = new List<string>();
            if (!IsHidden(page)) Walk(page, paragraphs);
            pages.Add(new(title, paragraphs.AsReadOnly()));
        }
        if (pages.Count == 0) throw Invalid();
        return new(pages.AsReadOnly());

        bool IsHidden(XElement element) => (string?)element.Attribute(Draw + "layer") is { } layer &&
            hidden.Contains(layer);

        void Walk(XElement element, List<string> paragraphs)
        {
            foreach (var child in element.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (IsHidden(child)) continue; // Suppress the entire object or group, not just its wrapper.
                if (child.Name == Text + "p" || child.Name == Text + "h")
                {
                    var buffer = new StringBuilder();
                    CollectText(child, buffer);
                    var line = buffer.ToString();
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (++paragraphCount > MaximumParagraphs || (characterCount += line.Length) > MaximumDisplayChars)
                        throw Invalid();
                    paragraphs.Add(line);
                }
                else if (child.Name.Namespace == Draw && child.Name.LocalName is "g" or "frame" or "text-box" or "custom-shape" ||
                         child.Name.Namespace == Text && child.Name.LocalName is "list" or "list-item" ||
                         child.Name.Namespace == Table && child.Name.LocalName is "table" or "table-row" or "table-cell")
                {
                    Walk(child, paragraphs);
                }
                // Everything else is inert and omitted: resources, events, notes,
                // scripts, opaque shapes and foreign elements.
            }
        }

        void CollectText(XElement parent, StringBuilder buffer)
        {
            foreach (var item in parent.Nodes())
            {
                token.ThrowIfCancellationRequested();
                if (item is XText literal)
                {
                    if (literal.Value.Length > MaximumParagraphChars - buffer.Length) throw Invalid();
                    buffer.Append(literal.Value);
                }
                else if (item is XElement child && !IsHidden(child) && child.Name.Namespace == Text)
                {
                    switch (child.Name.LocalName)
                    {
                        case "span":
                        case "a":
                            CollectText(child, buffer); // Link text only; no href is read.
                            break;
                        case "s":
                            var repeat = (string?)child.Attribute(Text + "c");
                            if (!int.TryParse(repeat, NumberStyles.None, CultureInfo.InvariantCulture, out var count)) count = 1;
                            if (count < 1 || count > MaximumParagraphChars - buffer.Length) throw Invalid();
                            buffer.Append(' ', count);
                            break;
                        case "tab":
                        case "line-break":
                            if (buffer.Length >= MaximumParagraphChars) throw Invalid();
                            buffer.Append(child.Name.LocalName == "tab" ? '\t' : '\n');
                            break;
                    }
                }
            }
        }
    }

    private static XElement? ReadPart(ZipArchive archive, string name, bool optional, CancellationToken token)
    {
        var matches = archive.Entries.Where(entry => entry.FullName == name).Take(2).ToArray();
        if (matches.Length == 0 && optional) return null;
        if (matches.Length != 1 || matches[0].Length is <= 0 or > MaximumPartBytes) throw Invalid();
        using var content = new MemoryStream(capacity: (int)matches[0].Length);
        using (var encoded = matches[0].Open())
        {
            var buffer = new byte[8192];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = encoded.Read(buffer);
                if (count == 0) break;
                if (content.Length + count > MaximumPartBytes) throw Invalid();
                content.Write(buffer.AsSpan(0, count));
            }
        }
        if (content.Length != matches[0].Length) throw Invalid();
        content.Position = 0;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumPartBytes,
            MaxCharactersFromEntities = 1024, IgnoreComments = true, IgnoreProcessingInstructions = true
        };
        try
        {
            using (var check = XmlReader.Create(content, settings))
            {
                var nodes = 0;
                while (check.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (++nodes > 100_000 || check.Depth >= MaximumDepth) throw Invalid();
                }
            }
            content.Position = 0;
            using var read = XmlReader.Create(content, settings);
            return XDocument.Load(read, LoadOptions.PreserveWhitespace).Root ?? throw Invalid();
        }
        catch (XmlException) { throw Invalid(); }
    }

    // Validate the actual bounded classic central directory before ZipArchive
    // materializes entries. No ZIP64/multivolume or extra trailing archive data.
    private static int ValidateDirectory(Stream input, CancellationToken token)
    {
        const int endSize = 22;
        var tail = new byte[(int)Math.Min(input.Length, endSize + ushort.MaxValue)];
        input.Position = input.Length - tail.Length;
        input.ReadExactly(tail);
        Span<byte> header = stackalloc byte[46];
        for (var index = tail.Length - endSize; index >= 0; index--)
        {
            var eocd = tail.AsSpan(index);
            if (BinaryPrimitives.ReadUInt32LittleEndian(eocd) != 0x06054b50 ||
                eocd.Length != endSize + BinaryPrimitives.ReadUInt16LittleEndian(eocd[20..])) continue;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..]);
            var end = (long)offset + length;
            if (count is 0 or > MaximumEntries || BinaryPrimitives.ReadUInt32LittleEndian(eocd[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(eocd[8..]) != count || length < 46L * count ||
                end != input.Length - eocd.Length) throw Invalid();
            input.Position = offset;
            for (var entry = 0; entry < count; entry++)
            {
                token.ThrowIfCancellationRequested();
                if (end - input.Position < header.Length) throw Invalid();
                input.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014b50 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(header[34..]) != 0) throw Invalid();
                var extra = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) +
                    BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
                if (extra > end - input.Position) throw Invalid();
                input.Position += extra;
            }
            if (input.Position != end) throw Invalid();
            return count;
        }
        throw Invalid();
    }

    private static InvalidDataException Invalid() => new("odp-preview-invalid");
}
