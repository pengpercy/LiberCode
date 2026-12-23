using System.Xml.Linq;

namespace LiberCode.Core.Preview;

/// <summary>Bounded, inert, explicitly declared ordinary PNG members in one already-read EPUB ZIP snapshot.</summary>
internal sealed class EpubEmbeddedPngs(byte[] snapshot, XElement package, XElement manifest,
    string packagePath, byte[] containerBytes, byte[] packageBytes, CancellationToken token)
{
    private const int MaxAttempts = 4;
    private const int MaxImageBytes = 512 * 1024;
    private const int MaxTotalBytes = 1024 * 1024;
    private const int MaxPixels = 4 * 1024 * 1024;
    private const string XhtmlNs = "http://www.w3.org/1999/xhtml";
    private LocalArchivePreview? _archive;
    private bool _checked;
    private int _attempts, _inputLeft = MaxTotalBytes, _outputLeft = MaxTotalBytes, _pixelsLeft = MaxPixels;

    internal (IReadOnlyList<DocxEmbeddedPngPreview> Images, bool Omitted) ReadChapter(XElement body,
        XElement manifestItem, string chapterPath, byte[] chapterBytes)
    {
        var images = new List<DocxEmbeddedPngPreview>();
        var omitted = false;
        bool chapterChecked = false, chapterAllowed = false;
        // A document-level base can redirect relative URLs even when the
        // image's own src is literal. Stylesheets can hide image ancestors
        // beyond the inert native projection. Admit neither browser behavior.
        var document = body.AncestorsAndSelf().Last();
        if (document.DescendantsAndSelf().Any(node => (node.Name.NamespaceName is "" or XhtmlNs) &&
            (node.Name.LocalName.Equals("base", StringComparison.OrdinalIgnoreCase) ||
             node.Name.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase) ||
             node.Name.LocalName.Equals("link", StringComparison.OrdinalIgnoreCase))))
            return ([], body.Descendants().Any(node => (node.Name.NamespaceName is "" or XhtmlNs) &&
                node.Name.LocalName.Equals("img", StringComparison.OrdinalIgnoreCase)));
        // Only native visible text-container structure. No CSS evaluation,
        // hidden/active content, alternate source, or xml:base inheritance.
        if (Unambiguous(body) && body.Ancestors().All(Unambiguous))
            Walk(body);
        return (images.AsReadOnly(), omitted);

        void Walk(XElement owner)
        {
            foreach (var element in owner.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (element.Name.NamespaceName is not ("" or XhtmlNs) || !Unambiguous(element)) continue;
                if (element.Name.LocalName == "img")
                {
                    if (++_attempts > MaxAttempts)
                    {
                        omitted = true;
                        return;
                    }
                    if (!chapterChecked)
                    {
                        chapterChecked = true;
                        chapterAllowed = UnambiguousDeclaration(manifestItem) &&
                            LiteralPath(packagePath, (string?)manifestItem.Attribute("href")) == chapterPath &&
                            Archive() is { } archive &&
                            ExactBytes(archive, chapterPath, chapterBytes);
                    }
                    if (!chapterAllowed || !TryImage(element, chapterPath, out var image))
                        omitted = true;
                    else images.Add(image!);
                }
                else if (element.Name.LocalName is "p" or "div" or "section" or "article" or "figure" or "figcaption" or "span" or "blockquote")
                    Walk(element);
            }
        }
    }

    private LocalArchivePreview? Archive()
    {
        if (_checked) return _archive;
        _checked = true;
        if (!UnambiguousDeclaration(package) || !UnambiguousDeclaration(manifest) ||
            package.DescendantsAndSelf().Any(node => node.Attribute(XNamespace.Xml + "base") is not null))
            return null;
        try
        {
            var archive = LocalArchivePreview.Open("snapshot.zip", snapshot);
            if (ExactBytes(archive, "META-INF/container.xml", containerBytes) &&
                ExactBytes(archive, packagePath, packageBytes)) _archive = archive;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            // Preserve the existing ordinary text projection. A stricter
            // archive refusal never becomes permission to read another path.
        }
        return _archive;
    }

    private bool ExactBytes(LocalArchivePreview archive, string path, byte[] expected) =>
        archive.ReadEntry(path, out var data, token) == LocalArchiveEntryResult.Available &&
        data.Span.SequenceEqual(expected);

    private bool TryImage(XElement image, string chapterPath, out DocxEmbeddedPngPreview? result)
    {
        result = null;
        if (_inputLeft <= 0 || _outputLeft <= 0 || _pixelsLeft <= 0 ||
            image.Attributes().Any(a => a.IsNamespaceDeclaration ? false :
                a.Name.NamespaceName.Length != 0 || a.Name.LocalName is not ("src" or "alt" or "width" or "height" or "id")) ||
            LiteralPath(chapterPath, (string?)image.Attribute("src")) is not { } path ||
            !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return false;

        // A resolved alias (even through an escaped manifest href) also makes
        // the declaration ambiguous. Only one literal declared image/png wins.
        XElement? declaration = null;
        foreach (var candidate in manifest.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (candidate.Name.LocalName != "item" || candidate.Name.NamespaceName is not ("" or "http://www.idpf.org/2007/opf"))
                continue;
            string? resolved;
            try { resolved = EpubPreviewReader.ResolveArchivePath(packagePath, (string?)candidate.Attribute("href")); }
            catch (UriFormatException) { return false; }
            if (resolved != path) continue;
            if (declaration is not null) return false;
            declaration = candidate;
        }
        if (declaration is null || !UnambiguousDeclaration(declaration) ||
            LiteralPath(packagePath, (string?)declaration.Attribute("href")) != path ||
            (string?)declaration.Attribute("media-type") != "image/png" ||
            Archive() is not { } archive) return false;
        var entry = archive.Entries.SingleOrDefault(item => item.Path == path && !item.Directory);
        if (entry is null || entry.Size <= 0 || entry.Size > Math.Min(MaxImageBytes, _inputLeft)) return false;
        // Charge the advertised bounded bytes even when the CRC/decoder refuses.
        _inputLeft -= entry.Size;
        if (archive.ReadEntry(path, out var raw, token) != LocalArchiveEntryResult.Available ||
            raw.Length != entry.Size ||
            !DocxEmbeddedPngs.TrySanitize(raw.Span, _pixelsLeft, Math.Min(MaxImageBytes, _outputLeft), token,
                out var canonical, out var width, out var height, allowSignificantBits: true)) return false;
        _outputLeft -= canonical.Length;
        _pixelsLeft -= width * height;
        result = new(canonical, width, height);
        return true;
    }

    private static bool UnambiguousDeclaration(XElement element) =>
        element.AncestorsAndSelf().All(node => node.Attribute(XNamespace.Xml + "base") is null);

    private static bool Unambiguous(XElement node) =>
        node.Attribute("hidden") is null && node.Attribute("aria-hidden") is null &&
        node.Attribute("style") is null && node.Attribute("class") is null &&
        node.Attribute(XNamespace.Xml + "base") is null &&
        !node.Attributes().Any(a => a.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase));

    private static string? LiteralPath(string owner, string? href)
    {
        // Strict subset: no percent decoding, dot routing, URL or filesystem
        // syntax. Relative subdirectories stay inside the same ZIP snapshot.
        if (href is not { Length: > 0 and <= 1024 } || !Literal(href) ||
            (!string.IsNullOrEmpty(owner) && !Literal(owner))) return null;
        var slash = owner.LastIndexOf('/');
        var path = slash < 0 ? href : owner[..(slash + 1)] + href;
        return path.Length <= 1024 ? path : null;

        static bool Literal(string path) => path.Split('/').All(segment =>
            segment.Length > 0 && segment is not ("." or "..") &&
            segment.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'));
    }
}
