using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public sealed class DocxEmbeddedPngPreview
{
    internal DocxEmbeddedPngPreview(ReadOnlyMemory<byte> bytes, int width, int height) =>
        (Bytes, Width, Height) = (bytes, width, height);

    public ReadOnlyMemory<byte> Bytes { get; }
    public int Width { get; }
    public int Height { get; }
}

public sealed record DocxPreviewLine(string Text, bool Bold, int? FontHalfPoints, string? ColorHex);

/// <summary>A bounded, read-only projection of ordinary Word text and admitted inline PNGs. Package part names never become file paths.</summary>
public sealed record DocxDocumentPreview(IReadOnlyList<DocxPreviewLine> Lines)
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    private const int MaximumXmlBytes = 2 * 1024 * 1024;
    private const int MaximumXmlNodes = 48_000;
    private const int MaximumLines = 4000;
    private const int MaximumTextCharacters = 180_000;
    private const int MaximumBodyParagraphCharacters = 128 * 1024;
    private const string RelationshipsPart = "word/_rels/document.xml.rels";
    private const string RelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";

    public IReadOnlyList<DocxEmbeddedPngPreview> EmbeddedPngs { get; private init; } = [];
    public bool HasOmittedEmbeddedImages { get; private init; }
    public bool HasTruncatedBody { get; private init; }

    public IReadOnlyList<string> RetainedParts { get; private init; } = [];

    public static DocxDocumentPreview Read(Stream input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var copy = new MemoryStream();
        var block = new byte[8192];
        int read;
        while ((read = input.Read(block)) > 0)
        {
            token.ThrowIfCancellationRequested();
            if (copy.Length + read > MaximumArchiveBytes) throw Invalid();
            copy.Write(block, 0, read);
        }
        token.ThrowIfCancellationRequested();
        var archive = LocalArchivePreview.Open("document.zip", copy.ToArray());
        var files = archive.Entries.Where(entry => !entry.Directory).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        // The ordinary rich reader retains its original XML/DOM budget.
        // Only an otherwise verified, oversized, standalone body may opt into
        // the separate narrow streaming plain-text projection.
        const string documentPart = "word/document.xml";
        if (files.TryGetValue(documentPart, out var main) && main.Size > MaximumXmlBytes)
        {
            if (archive.Entries.Count != 1 || main.Size > DocxOversizedSimpleBody.MaximumBytes ||
                archive.ReadEntry(documentPart, out var xml, token) != LocalArchiveEntryResult.Available)
                throw Invalid();
            var simple = DocxOversizedSimpleBody.Read(xml, MaximumLines, MaximumTextCharacters,
                MaximumBodyParagraphCharacters, token);
            return new(simple.Lines)
            {
                HasTruncatedBody = simple.Truncated,
                RetainedParts = Array.AsReadOnly(new[] { documentPart })
            };
        }
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var inputBytes = 0;
        var lines = new List<DocxPreviewLine>();
        var totalCharacters = 0;
        try
        {
            var doc = Xml("word/document.xml", Word + "document", required: true)!;
            var body = doc.Element(Word + "body") ?? throw Invalid();
            // Xml has already validated the entire bounded part. Only trim its
            // private display projection, before collecting images or notes.
            var truncatedBody = KeepCompleteBodyPrefix(body, token);
            var relationships = Xml(RelationshipsPart, Package + "Relationships");
            var links = ReadRelationships(relationships);
            var images = DocxEmbeddedPngs.Read(body, relationships, archive, files, token);
            var numbering = DocxDecimalNumbering.Read(
                links.Values.Any(link => link is ("numbering", "word/numbering.xml"))
                    ? Xml("word/numbering.xml", Word + "numbering") : null, token);
            var styles = new Dictionary<string, XElement>(StringComparer.Ordinal);
            if (Xml("word/styles.xml", Word + "styles") is { } styleRoot)
                foreach (var style in styleRoot.Elements(Word + "style"))
                {
                    var id = (string?)style.Attribute(Word + "styleId");
                    if (id is { Length: > 0 and <= 128 } && !styles.TryAdd(id, style)) throw Invalid();
                    if (styles.Count > 1024) throw Invalid();
                }

            var requestedNotes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
            {
                ["footnotes"] = new(StringComparer.Ordinal), ["endnotes"] = new(StringComparer.Ordinal),
                ["comments"] = new(StringComparer.Ordinal)
            };
            var visitedParts = new HashSet<string>(StringComparer.Ordinal);
            Blocks(body, captureNotes: true);
            foreach (var section in body.Elements(Word + "sectPr").Concat(
                         body.Elements(Word + "p").Elements(Word + "pPr").Elements(Word + "sectPr")))
            foreach (var reference in section.Elements())
            {
                var role = reference.Name == Word + "headerReference" ? "header" :
                    reference.Name == Word + "footerReference" ? "footer" : null;
                if (role is null || (string?)reference.Attribute(Rel + "id") is not { } id ||
                    !links.TryGetValue(id, out var link) || link.Role != role || !visitedParts.Add(link.Path)) continue;
                if (Xml(link.Path, Word + (role == "header" ? "hdr" : "ftr")) is { } member)
                    Blocks(member, captureNotes: false);
            }
            foreach (var (role, ids) in requestedNotes)
            {
                if (ids.Count == 0 || !links.Values.Any(link => link.Role == role && link.Path == $"word/{role}.xml")) continue;
                if (Xml($"word/{role}.xml", Word + role) is not { } member) continue;
                foreach (var note in member.Elements(Word + role[..^1]))
                    if ((string?)note.Attribute(Word + "id") is { } id && ids.Remove(id)) Blocks(note, captureNotes: false);
            }
            token.ThrowIfCancellationRequested();
            return new(lines.AsReadOnly())
            {
                RetainedParts = Array.AsReadOnly(retained.Order(StringComparer.Ordinal).ToArray()),
                EmbeddedPngs = images.Pngs,
                HasTruncatedBody = truncatedBody,
                HasOmittedEmbeddedImages = images.Omitted
            };

            void Blocks(XElement parent, bool captureNotes)
            {
                foreach (var blockNode in parent.Elements())
                {
                    token.ThrowIfCancellationRequested();
                    if (blockNode.Name == Word + "p") Paragraph(blockNode, default, captureNotes);
                    else if (blockNode.Name == Word + "tbl")
                    {
                        var tableId = Value(blockNode.Element(Word + "tblPr")?.Element(Word + "tblStyle"));
                        var tableMarks = ResolveStyle(tableId, "table", 0);
                        foreach (var cell in blockNode.Elements(Word + "tr").Elements(Word + "tc"))
                        foreach (var paragraph in cell.Elements(Word + "p"))
                            Paragraph(paragraph, tableMarks, captureNotes);
                    }
                }
            }

            void Paragraph(XElement paragraph, Marks inherited, bool captureNotes)
            {
                var property = paragraph.Element(Word + "pPr");
                var marker = captureNotes && !paragraph.Elements(Word + "pPr").Skip(1).Any()
                    ? numbering.TakeMarker(property) : null;
                var paragraphMarks = inherited.Overlay(ResolveStyle(Value(property?.Element(Word + "pStyle")), "paragraph", 0))
                    .Overlay(ReadMarks(property?.Element(Word + "rPr")));
                foreach (var run in DisplayRuns(paragraph).OrderBy(run => run, XNode.DocumentOrderComparer))
                {
                    if (captureNotes)
                    foreach (var child in run.Elements())
                    {
                        var role = child.Name == Word + "footnoteReference" ? "footnotes" :
                            child.Name == Word + "endnoteReference" ? "endnotes" :
                            child.Name == Word + "commentReference" ? "comments" : null;
                        if (role is not null && (string?)child.Attribute(Word + "id") is { Length: > 0 and <= 16 } id)
                            requestedNotes[role].Add(id);
                    }
                    var propertyRun = run.Element(Word + "rPr");
                    var marks = paragraphMarks.Overlay(ResolveStyle(Value(propertyRun?.Element(Word + "rStyle")), "character", 0))
                        .Overlay(ReadMarks(propertyRun));
                    var text = string.Concat(run.Elements().Select(element => element.Name == Word + "t" ? element.Value :
                        element.Name == Word + "tab" ? "\t" : element.Name == Word + "br" ? "\n" : ""));
                    if (text.Length == 0) continue;
                    if (marker is not null)
                    {
                        text = marker + text;
                        marker = null;
                    }
                    if (text.Length > MaximumTextCharacters - totalCharacters || lines.Count == MaximumLines) throw Invalid();
                    totalCharacters += text.Length;
                    lines.Add(new(text, marks.Bold ?? false, marks.HalfPoints, marks.Color));
                }
            }

            Marks ResolveStyle(string? id, string type, int depth)
            {
                if (depth == 8 || id is null || !styles.TryGetValue(id, out var style) ||
                    (string?)style.Attribute(Word + "type") != type) return default;
                var marks = ResolveStyle(Value(style.Element(Word + "basedOn")), type, depth + 1)
                    .Overlay(ReadMarks(style.Element(Word + "rPr")));
                if (type == "table" && style.Elements(Word + "tblStylePr").FirstOrDefault(item =>
                        (string?)item.Attribute(Word + "type") == "wholeTable") is { } whole)
                    marks = marks.Overlay(ReadMarks(whole.Element(Word + "rPr")));
                return marks;
            }
        }
        catch (XmlException error) { throw Invalid(error); }

        XElement? Xml(string name, XName expectedRoot, bool required = false)
        {
            if (!files.TryGetValue(name, out var entry)) return required ? throw Invalid() : null;
            if (entry.Size <= 0 || entry.Size > MaximumXmlBytes || inputBytes + entry.Size > 8 * 1024 * 1024 ||
                archive.ReadEntry(name, out var bytes, token) != LocalArchiveEntryResult.Available) throw Invalid();
            inputBytes += entry.Size;
            var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumXmlBytes, IgnoreComments = true, IgnoreProcessingInstructions = true };
            using var member = new MemoryStream(bytes.ToArray(), writable: false);
            using (var validation = XmlReader.Create(member, options))
            {
                var nodes = 0;
                while (validation.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (++nodes > MaximumXmlNodes || validation.Depth > 40 || validation.AttributeCount > 64)
                        throw Invalid();
                }
            }
            member.Position = 0;
            using var reader = XmlReader.Create(member, options);
            var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
            if (root?.Name != expectedRoot) throw Invalid();
            retained.Add(name);
            return root;
        }
    }

    private static IEnumerable<XElement> DisplayRuns(XElement paragraph) => paragraph.Elements(Word + "r")
        .Concat(paragraph.Elements(Word + "hyperlink").Elements(Word + "r"));

    private static bool KeepCompleteBodyPrefix(XElement body, CancellationToken token)
    {
        var blocks = body.Elements().ToArray();
        var remainingRuns = MaximumLines;
        for (var i = 0; i < blocks.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!blocks[i].DescendantsAndSelf(Word + "p").Any(ExceedsBudget) && FitsDisplayRuns(blocks[i])) continue;
            // Never cut through a paragraph or table: all following body
            // blocks and their image/note references are outside the preview.
            for (var j = i; j < blocks.Length; j++)
            {
                token.ThrowIfCancellationRequested();
                blocks[j].Remove();
            }
            return true;
        }
        return false;

        bool FitsDisplayRuns(XElement block)
        {
            // Match the text projection, not all XML nodes: an empty style
            // run emits no line. A block that crosses the existing display
            // budget is omitted whole, before its note/image collection.
            var paragraphs = block.Name == Word + "p" ? Enumerable.Repeat(block, 1) :
                block.Name == Word + "tbl" ? block.Elements(Word + "tr").Elements(Word + "tc").Elements(Word + "p") : [];
            foreach (var run in paragraphs.SelectMany(DisplayRuns))
            {
                token.ThrowIfCancellationRequested();
                if (run.Elements().Any(element => element.Name == Word + "tab" || element.Name == Word + "br" ||
                    element.Name == Word + "t" && element.Value.Length != 0) && --remainingRuns < 0)
                    return false;
            }
            return true;
        }

        bool ExceedsBudget(XElement paragraph)
        {
            var remaining = MaximumBodyParagraphCharacters;
            foreach (var text in paragraph.Descendants(Word + "t"))
            {
                token.ThrowIfCancellationRequested();
                var length = text.Value.Length;
                if (length > remaining) return true;
                remaining -= length;
            }
            return false;
        }
    }

    private static Dictionary<string, (string Role, string Path)> ReadRelationships(XElement? root)
    {
        var known = new Dictionary<string, (string Role, string Path)>(StringComparer.Ordinal);
        if (root is null) return known;
        foreach (var relationship in root.Elements(Package + "Relationship"))
        {
            if ((string?)relationship.Attribute("Id") is not { Length: > 0 and <= 128 } id ||
                (string?)relationship.Attribute("Type") is not { } type || !type.StartsWith(RelationshipType, StringComparison.Ordinal) ||
                (string?)relationship.Attribute("TargetMode") is not (null or "Internal") ||
                (string?)relationship.Attribute("Target") is not { Length: > 0 and <= 64 } target) continue;
            var role = type[RelationshipType.Length..];
            // Reject the exact encoded-parent header alias of the ordinary
            // body part, even if the section never references this relation.
            // This is only a literal package-name conflict, not decoding,
            // resolving or opening a part. Other unadmitted targets retain
            // their existing ignore behavior.
            if (role == "header" && target.Length == "%2e%2e/word/document.xml".Length &&
                target.AsSpan(0, 6).Equals("%2e%2e", StringComparison.OrdinalIgnoreCase) &&
                target.AsSpan(6).SequenceEqual("/word/document.xml"))
                throw new InvalidDataException("Word header relationship aliases the document body part.");
            var part = role is "header" or "footer" ? SectionPart(target, role) :
                (role is "footnotes" or "endnotes" or "comments" or "numbering") && target == role + ".xml" ? "word/" + target : null;
            if (part is not null && !known.TryAdd(id, (role, part))) throw Invalid();
            if (known.Count > 64) throw Invalid();
        }
        return known;

        static string? SectionPart(string target, string role)
        {
            // These are aliases in an immutable ZIP catalog, not host paths.
            // Match only the two known prefixes and a role-specific literal
            // leaf. Do not URI-decode, normalize generically, or traverse.
            var leaf = target.AsSpan();
            if (leaf.StartsWith("/word/", StringComparison.Ordinal)) leaf = leaf[6..];
            else if (leaf.StartsWith("%2e%2e", StringComparison.OrdinalIgnoreCase) &&
                leaf[6..].StartsWith("/word/", StringComparison.Ordinal)) leaf = leaf[12..];
            if (!leaf.StartsWith(role, StringComparison.Ordinal) || !leaf.EndsWith(".xml", StringComparison.Ordinal))
                return null;
            var digits = leaf[role.Length..^4];
            if (digits.StartsWith(" ", StringComparison.Ordinal))
            {
                digits = digits[1..];
                if (digits.IsEmpty) return null;
            }
            if (digits.Length > 4 || digits.IndexOfAnyExceptInRange('0', '9') >= 0) return null;
            return "word/" + leaf.ToString();
        }
    }

    private readonly record struct Marks(bool? Bold, int? HalfPoints, string? Color)
    {
        public Marks Overlay(Marks other) =>
            new(other.Bold ?? Bold, other.HalfPoints ?? HalfPoints, other.Color ?? Color);
    }

    private static string? Value(XElement? property) => (string?)property?.Attribute(Word + "val");

    private static Marks ReadMarks(XElement? properties)
    {
        var bold = properties?.Element(Word + "b");
        var size = Value(properties?.Element(Word + "sz"));
        var color = Value(properties?.Element(Word + "color"));
        return new(bold is null ? null : Value(bold) switch { null or "true" or "1" or "on" => true,
                "false" or "0" or "off" => false, _ => null },
            int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var points) && points is >= 8 and <= 192
                ? points : null,
            color is { Length: 6 } && color.All(char.IsAsciiHexDigit) ? "#" + color.ToUpperInvariant() : null);
    }

    private static InvalidDataException Invalid(Exception? cause = null) =>
        new("Invalid, unsupported, or over-limit Word document preview.", cause);
}
