using System.Globalization;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public enum OdtBlockKind { Paragraph, Heading, Divider }

public readonly record struct OdtTextStyle(bool? Bold = null, bool? Italic = null, bool? Underline = null, bool? Strikethrough = null)
{
    internal OdtTextStyle With(OdtTextStyle explicitValues) => new(explicitValues.Bold ?? Bold,
        explicitValues.Italic ?? Italic, explicitValues.Underline ?? Underline, explicitValues.Strikethrough ?? Strikethrough);
}

public sealed record OdtInlineRun(string Text, OdtTextStyle Style, bool Superscript = false);
public sealed record OdtBlock(OdtBlockKind Kind, int HeadingLevel, IReadOnlyList<OdtInlineRun> Runs);
public sealed record OdtDocumentPreview(IReadOnlyList<OdtBlock> Blocks, bool Truncated)
{
    public IReadOnlyList<DocxEmbeddedPngPreview> Images { get; init; } = [];
    public bool HasOmittedImages { get; init; }
}

/// <summary>Display-only ODT paragraphs, headings, generated index bodies, and notes. No HTML or external resources.</summary>
public static class OdtPreviewReader
{
    public const int MaximumArchiveBytes = OdtPreviewPackage.MaximumArchiveBytes;
    public const int MaximumBlocks = 512;
    public const int MaximumRuns = 8192;
    public const int MaximumTextCharacters = 128 * 1024;
    private const int MaximumNotes = 128;
    private const int MaximumStyles = 4096;

    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    private static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    private static readonly HashSet<string> Indexes = new(StringComparer.Ordinal)
    {
        "table-of-content", "illustration-index", "table-index", "object-index",
        "user-index", "alphabetical-index", "bibliography"
    };

    public static OdtDocumentPreview Read(Stream stream, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        token.ThrowIfCancellationRequested();
        if (!stream.CanRead || !stream.CanSeek) throw OdtPreviewPackage.Invalid();
        var length = stream.Length;
        if (length is < 22 or > MaximumArchiveBytes) throw OdtPreviewPackage.Invalid();
        var snapshot = new byte[checked((int)length)];
        stream.Position = 0;
        for (var offset = 0; offset < snapshot.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(snapshot.AsSpan(offset, Math.Min(32 * 1024, snapshot.Length - offset)));
            if (count == 0) throw OdtPreviewPackage.Invalid();
            offset += count;
        }
        if (stream.ReadByte() != -1) throw OdtPreviewPackage.Invalid();
        using var owned = new MemoryStream(snapshot, writable: false);
        var (content, styles, contentBytes) = OdtPreviewPackage.Read(owned, token);
        if (content.Root is not { } root || root.Name != Office + "document-content" ||
            root.Element(Office + "body")?.Element(Office + "text") is not { } body ||
            (styles is not null && styles.Root?.Name != Office + "document-styles"))
            throw OdtPreviewPackage.Invalid();

        var projection = new Projection(root, styles?.Root, token).Project(body);
        var images = OdtEmbeddedPngs.Read(snapshot, root, body, contentBytes, projection.Truncated, token);
        return projection with { Images = images.Images, HasOmittedImages = images.Omitted };
    }

    private sealed record StyleDef(string? Parent, OdtTextStyle Properties);
    private sealed record Note(string Citation, XElement Body);

    private sealed class Projection
    {
        private readonly Dictionary<(string Family, string Name), StyleDef> _styles = new();
        private readonly Dictionary<string, OdtTextStyle> _defaults = new(StringComparer.Ordinal);
        private readonly List<OdtBlock> _blocks = [];
        private readonly List<Note> _notes = [];
        private readonly CancellationToken _token;
        private int _chars;
        private int _runs;
        private bool _truncated;
        private bool AtLimit => _blocks.Count >= MaximumBlocks || _runs >= MaximumRuns || _chars >= MaximumTextCharacters;

        internal Projection(XElement content, XElement? styles, CancellationToken token)
        {
            _token = token;
            IndexStyles(styles);
            IndexStyles(content);
        }

        internal OdtDocumentPreview Project(XElement body)
        {
            ReadBlocks(body.Elements(), notesAllowed: true);
            if (_notes.Count != 0)
            {
                if (AtLimit) _truncated = true;
                else
                {
                    _blocks.Add(new(OdtBlockKind.Divider, 0, Array.Empty<OdtInlineRun>()));
                    foreach (var note in _notes)
                    {
                        if (AtLimit) { _truncated = true; break; }
                        ReadBlocks(note.Body.Elements(), notesAllowed: false, citation: note.Citation);
                    }
                }
            }
            return new(_blocks.AsReadOnly(), _truncated);
        }

        private void IndexStyles(XElement? document)
        {
            if (document is null) return;
            foreach (var section in document.Elements().Where(n => n.Name == Office + "styles" || n.Name == Office + "automatic-styles"))
                foreach (var definition in section.Elements())
                {
                    _token.ThrowIfCancellationRequested();
                    if (definition.Name != Style + "default-style" && definition.Name != Style + "style") continue;
                    var family = (string?)definition.Attribute(Style + "family");
                    if (family is not ("paragraph" or "text")) continue;
                    var properties = ReadStyle(definition.Element(Style + "text-properties"));
                    if (definition.Name == Style + "default-style") { _defaults[family] = properties; continue; }
                    var name = (string?)definition.Attribute(Style + "name");
                    if (string.IsNullOrEmpty(name) || name.Length > 256) continue;
                    if (_styles.Count >= MaximumStyles && !_styles.ContainsKey((family, name))) { _truncated = true; continue; }
                    _styles[(family, name)] = new((string?)definition.Attribute(Style + "parent-style-name"), properties);
                }
        }

        private OdtTextStyle ResolveStyle(string family, string? name, OdtTextStyle baseline)
        {
            if (string.IsNullOrEmpty(name)) return baseline;
            var chain = new List<OdtTextStyle>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (!string.IsNullOrEmpty(name) && chain.Count < 32 && visited.Add(name) &&
                   _styles.TryGetValue((family, name), out var definition))
            {
                chain.Add(definition.Properties);
                name = definition.Parent;
            }
            for (var index = chain.Count - 1; index >= 0; index--) baseline = baseline.With(chain[index]);
            return baseline;
        }

        private static OdtTextStyle ReadStyle(XElement? properties)
        {
            if (properties is null) return default;
            bool? bold = ((string?)properties.Attribute(Fo + "font-weight")) switch
            {
                "bold" or "bolder" => true, "normal" or "lighter" => false,
                { } raw when int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var weight) => weight >= 600,
                _ => null
            };
            bool? italic = ((string?)properties.Attribute(Fo + "font-style")) switch
            {
                "italic" or "oblique" => true, "normal" => false, _ => null
            };
            return new(bold, italic, Decoration("text-underline"), Decoration("text-line-through"));

            bool? Decoration(string prefix)
            {
                var line = (string?)properties.Attribute(Style + (prefix + "-style"));
                var type = (string?)properties.Attribute(Style + (prefix + "-type"));
                return line == "none" || type == "none" ? false : line is not null || type is not null ? true : null;
            }
        }

        private string? ReadBlocks(IEnumerable<XElement> elements, bool notesAllowed, string? citation = null)
        {
            foreach (var element in elements)
            {
                _token.ThrowIfCancellationRequested();
                if (AtLimit) { _truncated = true; return citation; }
                if (element.Name.Namespace != Text) continue;
                var kind = element.Name.LocalName;
                if (kind is "p" or "h")
                {
                    var level = 0;
                    if (kind == "h") level = int.TryParse((string?)element.Attribute(Text + "outline-level"),
                        NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? Math.Clamp(parsed, 1, 6) : 2;
                    var baseline = _defaults.GetValueOrDefault("text").With(_defaults.GetValueOrDefault("paragraph"));
                    var paragraph = ResolveStyle("paragraph", Name(element), baseline);
                    var runs = new List<OdtInlineRun>();
                    if (!string.IsNullOrEmpty(citation))
                    {
                        AddRun(runs, citation, paragraph, superscript: true);
                        citation = null;
                    }
                    ReadInline(element.Nodes(), paragraph, runs, notesAllowed);
                    _blocks.Add(new(kind == "h" ? OdtBlockKind.Heading : OdtBlockKind.Paragraph, level, runs.AsReadOnly()));
                }
                else if (Indexes.Contains(kind))
                {
                    if (element.Element(Text + "index-body") is { } materialized)
                        citation = ReadBlocks(materialized.Elements(), notesAllowed, citation);
                }
                else if (kind is "section" or "list" or "list-item" or "list-header" or "index-title")
                    citation = ReadBlocks(element.Elements(), notesAllowed, citation);
            }
            return citation;
        }

        private void ReadInline(IEnumerable<XNode> nodes, OdtTextStyle inherited, List<OdtInlineRun> runs, bool notesAllowed)
        {
            foreach (var node in nodes)
            {
                _token.ThrowIfCancellationRequested();
                if (AtLimit) { _truncated = true; return; }
                if (node is XText text) { AddRun(runs, text.Value, inherited); continue; }
                if (node is not XElement element || element.Name.Namespace != Text) continue;
                switch (element.Name.LocalName)
                {
                    case "span":
                    case "a": // Render only the supplied label, never follow attributes.
                        var style = ResolveStyle("text", Name(element), inherited);
                        ReadInline(element.Nodes(), style, runs, notesAllowed);
                        break;
                    case "s":
                        AddRun(runs, new string(' ', Spaces(element)), inherited);
                        break;
                    case "line-break":
                        AddRun(runs, "\n", inherited);
                        break;
                    case "tab":
                        AddRun(runs, "\t", inherited);
                        break;
                    case "note" when notesAllowed:
                        var explicitCitation = element.Element(Text + "note-citation")?.Value;
                        var citation = string.IsNullOrWhiteSpace(explicitCitation) ? "" : explicitCitation.Trim();
                        if (citation.Length > 128)
                        {
                            citation = Prefix(citation, 128);
                            _truncated = true;
                        }
                        AddRun(runs, citation, inherited, superscript: true);
                        if (element.Element(Text + "note-body") is { } noteBody && noteBody.HasElements)
                        {
                            if (_notes.Count < MaximumNotes) _notes.Add(new(citation, noteBody));
                            else _truncated = true;
                        }
                        break;
                }
            }
        }

        private void AddRun(List<OdtInlineRun> runs, string text, OdtTextStyle style, bool superscript = false)
        {
            if (text.Length == 0) return;
            if (_runs >= MaximumRuns || _chars >= MaximumTextCharacters) { _truncated = true; return; }
            var limited = Prefix(text, MaximumTextCharacters - _chars);
            if (limited.Length < text.Length) _truncated = true;
            if (limited.Length == 0) return;
            _chars += limited.Length;
            runs.Add(new(limited, style, superscript));
            _runs++;
        }

        private int Spaces(XElement element)
        {
            var count = (string?)element.Attribute(Text + "c");
            if (string.IsNullOrEmpty(count) || !count.All(char.IsAsciiDigit)) return 1;
            var spaceLimit = Math.Min(MaximumTextCharacters - _chars, 4096);
            var total = 0;
            foreach (var ch in count)
            {
                total = total * 10 + (ch - '0');
                if (total <= spaceLimit) continue;
                _truncated = true;
                return spaceLimit;
            }
            return Math.Max(1, total);
        }

        private static string? Name(XElement element) => (string?)element.Attribute(Text + "style-name");
        private static string Prefix(string value, int maximum)
        {
            if (value.Length <= maximum) return value;
            if (maximum > 0 && char.IsHighSurrogate(value[maximum - 1])) maximum--;
            return value[..maximum];
        }
    }
}
