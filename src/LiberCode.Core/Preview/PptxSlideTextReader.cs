using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public sealed record PptxSlideText(IReadOnlyList<string> Paragraphs);
public sealed record PptxPresentationText(IReadOnlyList<PptxSlideText> Slides);

/// <summary>Bounded read-only, ordinary PowerPoint shape text. Not a slide layout or resource renderer.</summary>
public static class PptxSlideTextReader
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    public const int MaximumPartBytes = 2 * 1024 * 1024;
    private const int MaximumXmlBytes = 8 * 1024 * 1024;
    private const int MaximumSlides = 200;
    private const int MaximumNodes = 48_000;
    private const int MaximumParagraphs = 4000;
    private const int MaximumParagraphChars = 16 * 1024;
    private const int MaximumDisplayChars = 512 * 1024;
    private const string PresentationPart = "ppt/presentation.xml";
    private const string PresentationType = "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml";
    private const string SlideType = "application/vnd.openxmlformats-officedocument.presentationml.slide+xml";
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = Office;
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static PptxPresentationText Read(byte[] snapshot, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        token.ThrowIfCancellationRequested();
        if (snapshot.Length is < 22 or > MaximumArchiveBytes) throw Invalid();
        var archive = LocalArchivePreview.Open("presentation.zip", snapshot);
        // Apply the native PPTX XML member budget to every declared XML part,
        // even an unreferenced part or a mixed-case extension. The validated
        // classic ZIP directory provides the declared expanded size; do not
        // open or inflate an oversized member merely to reject it. This is
        // PPTX-specific and does not change generic archive browsing or the
        // stricter budgets on actual referenced XML reads.
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Directory && entry.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                entry.Size > MaximumXmlBytes)
                throw new InvalidDataException("Declared PPTX XML part exceeds the 8 MiB expanded-size limit.");
        }
        var entries = archive.Entries.Where(entry => !entry.Directory).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var caseCounts = entries.Keys.GroupBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var remainingBytes = MaximumXmlBytes;
        var nodes = 0;
        var paragraphs = 0;
        var characters = 0;
        var typeDocument = ReadPart("[Content_Types].xml", Types + "Types");
        var overrides = new Dictionary<string, string>(StringComparer.Ordinal);
        var overrideSpellings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in typeDocument.Elements(Types + "Override"))
        {
            token.ThrowIfCancellationRequested();
            if ((string?)item.Attribute("PartName") is not { Length: > 0 and <= 256 } part ||
                (string?)item.Attribute("ContentType") is not { Length: > 0 and <= 256 } type ||
                !overrideSpellings.Add(part) || !overrides.TryAdd(part, type) || type.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase) ||
                type.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        }
        if (overrides.GetValueOrDefault("/" + PresentationPart) != PresentationType) throw Invalid();

        var packageRelationships = ReadPart("_rels/.rels", Rel + "Relationships");
        var packageIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relationship in packageRelationships.Elements(Rel + "Relationship"))
        {
            token.ThrowIfCancellationRequested();
            if ((string?)relationship.Attribute("Id") is not { Length: > 0 and <= 128 } id ||
                !packageIds.Add(id)) throw Invalid();
        }
        var officeDocuments = packageRelationships.Elements(Rel + "Relationship")
            .Where(item => (string?)item.Attribute("Type") == Office + "/officeDocument").Take(2).ToArray();
        if (officeDocuments.Length != 1 ||
            (string?)officeDocuments[0].Attribute("TargetMode") is not (null or "Internal") ||
            (string?)officeDocuments[0].Attribute("Target") is not ("ppt/presentation.xml" or "/ppt/presentation.xml"))
            throw Invalid();

        var presentation = ReadPart(PresentationPart, P + "presentation");
        var slideList = Single(presentation, P + "sldIdLst");
        var relationships = ReadPart("ppt/_rels/presentation.xml.rels", Rel + "Relationships");
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var relationshipSlideParts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relationship in relationships.Elements(Rel + "Relationship"))
        {
            token.ThrowIfCancellationRequested();
            if ((string?)relationship.Attribute("Id") is not { Length: > 0 and <= 128 } id ||
                !byId.TryAdd(id, relationship)) throw Invalid();
            if ((string?)relationship.Attribute("Type") == Office + "/slide" &&
                ((string?)relationship.Attribute("TargetMode") is not (null or "Internal") ||
                 SlidePart((string?)relationship.Attribute("Target")) is not { } part ||
                 !relationshipSlideParts.Add(part))) throw Invalid();
        }
        var seenIds = new HashSet<uint>();
        var seenParts = new HashSet<string>(StringComparer.Ordinal);
        var slides = new List<PptxSlideText>();
        foreach (var item in slideList.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (slides.Count == MaximumSlides || item.Name != P + "sldId" ||
                !uint.TryParse((string?)item.Attribute("id"), NumberStyles.None, CultureInfo.InvariantCulture, out var slideId) ||
                slideId < 256 || !seenIds.Add(slideId) ||
                (string?)item.Attribute(R + "id") is not { } relationshipId ||
                !byId.TryGetValue(relationshipId, out var relationship) ||
                (string?)relationship.Attribute("Type") != Office + "/slide" ||
                (string?)relationship.Attribute("TargetMode") is not (null or "Internal") ||
                SlidePart((string?)relationship.Attribute("Target")) is not { } path ||
                !seenParts.Add(path) || overrides.GetValueOrDefault("/" + path) != SlideType)
                throw Invalid();

            var slide = ReadPart(path, P + "sld");
            if ((string?)slide.Attribute("show") is not (null or "1" or "true")) throw Invalid();
            var tree = Single(Single(slide, P + "cSld"), P + "spTree");
            var lines = new List<string>();
            // Only direct ordinary shapes, not group descendants, notes,
            // masters, embedded objects, fields or linked resources.
            foreach (var shape in tree.Elements(P + "sp"))
            {
                token.ThrowIfCancellationRequested();
                var nonVisual = Single(Single(shape, P + "nvSpPr"), P + "cNvPr");
                if ((string?)nonVisual.Attribute("hidden") is not (null or "0" or "false")) throw Invalid();
                var bodies = shape.Elements(P + "txBody").Take(2).ToArray();
                if (bodies.Length > 1) throw Invalid();
                if (bodies.Length == 0) continue;
                foreach (var para in bodies[0].Elements(A + "p"))
                {
                    token.ThrowIfCancellationRequested();
                    if (++paragraphs > MaximumParagraphs) throw Invalid();
                    var text = new StringBuilder();
                    foreach (var child in para.Elements())
                    {
                        token.ThrowIfCancellationRequested();
                        if (child.Name == A + "r")
                        {
                            var t = Single(child, A + "t");
                            if (t.HasElements) throw Invalid();
                            Append(t.Value);
                        }
                        else if (child.Name == A + "br") Append("\n");
                    }
                    var value = text.ToString();
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    if (text.Length > MaximumDisplayChars - characters) throw Invalid();
                    characters += text.Length;
                    lines.Add(value);

                    void Append(string chunk)
                    {
                        if (chunk.Length > MaximumParagraphChars - text.Length) throw Invalid();
                        text.Append(chunk);
                    }
                }
            }
            slides.Add(new(lines.AsReadOnly()));
        }

        token.ThrowIfCancellationRequested();
        if (slides.Count == 0) throw Invalid();
        return new(slides.AsReadOnly());

        XElement ReadPart(string path, XName expected)
        {
            token.ThrowIfCancellationRequested();
            if (!entries.TryGetValue(path, out var entry) || caseCounts.GetValueOrDefault(path) != 1 || entry.Size is <= 0 ||
                entry.Size > Math.Min(MaximumPartBytes, remainingBytes) ||
                archive.ReadEntry(path, out var bytes, token) != LocalArchiveEntryResult.Available ||
                bytes.Length != entry.Size ||
                !System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out var segment) ||
                segment.Array is not { } buffer) throw Invalid();
            remainingBytes -= bytes.Length;
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumPartBytes, MaxCharactersFromEntities = 1024,
                IgnoreComments = true
            };
            try
            {
                using var stream = new MemoryStream(buffer, segment.Offset, segment.Count, writable: false);
                using (var scan = XmlReader.Create(stream, settings))
                    while (scan.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        nodes += 1 + scan.AttributeCount;
                        if (nodes > MaximumNodes || scan.Depth >= 32 ||
                            scan.NodeType is XmlNodeType.ProcessingInstruction or XmlNodeType.EntityReference ||
                            scan.NodeType == XmlNodeType.Element &&
                            (scan.GetAttribute("base", XNamespace.Xml.NamespaceName) is not null ||
                             scan.NamespaceURI == Compatibility.NamespaceName && scan.LocalName == "AlternateContent"))
                            throw Invalid();
                    }
                stream.Position = 0;
                using var reader = XmlReader.Create(stream, settings);
                return XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root is { } root &&
                    root.Name == expected ? root : throw Invalid();
            }
            catch (XmlException) { throw Invalid(); }
        }
    }

    private static XElement Single(XElement parent, XName name)
    {
        var matches = parent.Elements(name).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw Invalid();
    }

    private static string? SlidePart(string? target)
    {
        if (target is null) return null;
        const string prefix = "slides/slide";
        var local = target.StartsWith("/ppt/", StringComparison.Ordinal) ? target[5..] : target;
        if (!local.StartsWith(prefix, StringComparison.Ordinal) || !local.EndsWith(".xml", StringComparison.Ordinal) ||
            local.Length <= prefix.Length + 4 || local.Length > prefix.Length + 13) return null;
        var number = local.AsSpan(prefix.Length, local.Length - prefix.Length - 4);
        if (!char.IsAsciiDigit(number[0]) || number[0] == '0') return null;
        foreach (var c in number)
            if (!char.IsAsciiDigit(c)) return null;
        return "ppt/" + local;
    }

    private static InvalidDataException Invalid() => new("Unsupported or invalid ordinary PPTX slide text preview.");
}
