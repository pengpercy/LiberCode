using System.Xml.Linq;

namespace LiberCode.Core.Preview;

/// <summary>Only ordinary declared PNGs in the exact already-read ODT ZIP; never interpret a drawing or follow a link.</summary>
internal static class OdtEmbeddedPngs
{
    private const int MaxAttempts = 4;
    private const int MaxImageBytes = 512 * 1024;
    private const int MaxTotalBytes = 1024 * 1024;
    private const int MaxPixels = 4 * 1024 * 1024;
    private const int MaxManifestBytes = 128 * 1024;
    private const string OdtMime = "application/vnd.oasis.opendocument.text";
    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    private static readonly XNamespace Xlink = "http://www.w3.org/1999/xlink";
    private static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    private static readonly XNamespace Manifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";

    internal static (IReadOnlyList<DocxEmbeddedPngPreview> Images, bool Omitted) Read(byte[] snapshot,
        XElement root, XElement body, ReadOnlyMemory<byte> contentBytes, bool textTruncated, CancellationToken token)
    {
        // Only ordinary direct paragraphs in the visible read-only text model.
        // Nested drawings, styles, annotations, notes and rich/hidden layouts
        // are never interpreted as a source of images.
        var candidates = body.Elements(Text + "p")
            .SelectMany(paragraph => paragraph.Elements(Draw + "frame")
                .Where(frame => frame.Elements(Draw + "image").Any()))
            .Take(MaxAttempts + 1).ToArray();
        if (candidates.Length == 0) return ([], false);
        if (textTruncated || root.Elements(Office + "body").Count() != 1 ||
            body.Parent!.Elements(Office + "text").Count() != 1 ||
            body.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
            body.Parent.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
            root.DescendantsAndSelf().Any(node => node.Attribute(XNamespace.Xml + "base") is not null ||
                node.Name.LocalName is "event-listeners" or "event-listener" ||
                node.Name == Office + "scripts" && node.HasElements))
            return ([], true);

        var images = new List<DocxEmbeddedPngPreview>();
        var omitted = candidates.Length > MaxAttempts;
        try
        {
            var archive = LocalArchivePreview.Open("snapshot.zip", snapshot);
            // Same exact bytes as the text parser. CRC and ordinary member
            // admission must succeed before any mentioned image can be read.
            if (archive.ReadEntry("content.xml", out var checkedContent, token) != LocalArchiveEntryResult.Available ||
                !checkedContent.Span.SequenceEqual(contentBytes.Span) ||
                archive.Entries.SingleOrDefault(item => item.Path == "mimetype" && !item.Directory) is not { } mimeEntry ||
                mimeEntry.Size != OdtMime.Length ||
                archive.ReadEntry("mimetype", out var mimetype, token) != LocalArchiveEntryResult.Available ||
                !mimetype.Span.SequenceEqual("application/vnd.oasis.opendocument.text"u8) ||
                archive.Entries.SingleOrDefault(item => item.Path == "META-INF/manifest.xml" && !item.Directory) is not { } manifestEntry ||
                manifestEntry.Size is <= 0 or > MaxManifestBytes ||
                archive.ReadEntry("META-INF/manifest.xml", out var manifestBytes, token) != LocalArchiveEntryResult.Available ||
                ReadManifest(manifestBytes, token) is not { } declared)
                return ([], true);

            int inputLeft = MaxTotalBytes, outputLeft = MaxTotalBytes, pixelsLeft = MaxPixels;
            foreach (var frame in candidates.Take(MaxAttempts))
            {
                token.ThrowIfCancellationRequested();
                if (ImagePath(frame) is not { } path || !declared.TryGetValue(path, out var media) || media != "image/png" ||
                    inputLeft <= 0 || outputLeft <= 0 || pixelsLeft <= 0 ||
                    archive.Entries.SingleOrDefault(item => item.Path == path && !item.Directory) is not { } entry ||
                    entry.Size <= 0 || entry.Size > Math.Min(MaxImageBytes, inputLeft))
                {
                    omitted = true;
                    continue;
                }
                inputLeft -= entry.Size; // charge even malformed CRC/PNG
                if (archive.ReadEntry(path, out var raw, token) != LocalArchiveEntryResult.Available ||
                    raw.Length != entry.Size ||
                    !DocxEmbeddedPngs.TrySanitize(raw.Span, pixelsLeft, Math.Min(MaxImageBytes, outputLeft), token,
                        out var canonical, out var width, out var height, allowSignificantBits: true))
                {
                    omitted = true;
                    continue;
                }
                outputLeft -= canonical.Length;
                pixelsLeft -= width * height;
                images.Add(new(canonical, width, height));
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            // Optional image projection must not remove the existing rich text.
            return ([], true);
        }
        return (images.AsReadOnly(), omitted);
    }

    private static Dictionary<string, string>? ReadManifest(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        var xml = OdtPreviewPackage.ParseBoundedXml(bytes, MaxManifestBytes, token);
        if (xml.Root is not { } root || root.Name != Manifest + "manifest" ||
            root.DescendantsAndSelf().Any(node => node.Attribute(XNamespace.Xml + "base") is not null))
            return null;
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in root.Elements())
        {
            token.ThrowIfCancellationRequested();
            // No encrypted or alternate manifest entries. An undecoded path
            // anywhere in this strict image manifest cannot become an alias.
            if (item.Name != Manifest + "file-entry" || item.HasElements ||
                (string?)item.Attribute(Manifest + "full-path") is not { } path ||
                (string?)item.Attribute(Manifest + "media-type") is not { } mime ||
                path != "/" && !Literal(path.EndsWith('/') ? path[..^1] : path) ||
                !entries.TryAdd(path, mime))
                return null;
        }
        return entries.TryGetValue("/", out var rootMime) && rootMime == OdtMime &&
            entries.TryGetValue("content.xml", out var contentMime) && contentMime == "text/xml"
            ? entries : null;
    }

    private static string? ImagePath(XElement frame)
    {
        var paragraph = frame.Parent!;
        if (paragraph.Attributes().Any(a => !a.IsNamespaceDeclaration) ||
            frame.Attributes().Any(a => !a.IsNamespaceDeclaration &&
                a.Name != Draw + "name" && a.Name != Text + "anchor-type" &&
                a.Name != Svg + "width" && a.Name != Svg + "height") ||
            (string?)frame.Attribute(Text + "anchor-type") != "as-char" ||
            frame.Elements().Take(2).ToArray() is not [var image] || image.Name != Draw + "image" ||
            frame.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)) ||
            image.HasElements || image.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)) ||
            image.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != Xlink + "href" &&
                a.Name != Xlink + "type" && a.Name != Xlink + "show" && a.Name != Xlink + "actuate") ||
            (string?)image.Attribute(Xlink + "type") is not (null or "simple") ||
            (string?)image.Attribute(Xlink + "show") is not (null or "embed") ||
            (string?)image.Attribute(Xlink + "actuate") is not (null or "onLoad") ||
            (string?)image.Attribute(Xlink + "href") is not { } path ||
            !path.StartsWith("Pictures/", StringComparison.Ordinal) ||
            !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !Literal(path))
            return null;
        // xlink metadata is lexical only: nothing is dispatched or followed.
        return path;
    }

    private static bool Literal(string path) => path is { Length: > 0 and <= 1024 } &&
        path.Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..") &&
            segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'));
}
