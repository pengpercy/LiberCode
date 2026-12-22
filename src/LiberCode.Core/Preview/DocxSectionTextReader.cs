using System.Text;
using System.Xml;

namespace LiberCode.Core.Preview;

public sealed record DocxSectionTextPage(int FirstParagraph, IReadOnlyList<string> Paragraphs, int? NextParagraph, int TotalParagraphs);

internal sealed record DocxSectionTextSnapshot(IReadOnlyList<string> Paragraphs)
{
    internal DocxSectionTextPage PageAt(int firstParagraph, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstParagraph);
        if (firstParagraph > Paragraphs.Count) throw new ArgumentOutOfRangeException(nameof(firstParagraph));
        if (count is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(count));
        var countHere = Math.Min(count, Paragraphs.Count - firstParagraph);
        var page = new string[countHere];
        for (var i = 0; i < page.Length; i++) page[i] = Paragraphs[firstParagraph + i];
        var end = firstParagraph + page.Length;
        return new(firstParagraph, Array.AsReadOnly(page), end < Paragraphs.Count ? end : null, Paragraphs.Count);
    }
}

// A separate plain-text body projection for already authorized package bytes.
// No styles, relationship interpretation, media, extraction or path lookup.
internal static class DocxSectionTextReader
{
    private const string DocumentPart = "word/document.xml";
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const int MaximumXmlBytes = 2 * 1024 * 1024;
    private const int MaximumNodes = 150_000;
    private const int MaximumParagraphs = 8192;
    private const int MaximumSnapshotCharacters = 180_000;
    private const int MaximumParagraphCharacters = 128 * 1024;

    // Decode once under a whole-snapshot plain-text budget; later page
    // navigation only projects a small detached immutable string range.
    internal static DocxSectionTextSnapshot ReadSnapshot(ReadOnlyMemory<byte> authorizedPackage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (authorizedPackage.Length is 0 or > DocxDocumentPreview.MaximumArchiveBytes) throw Invalid();
        var archive = LocalArchivePreview.Open("document.zip", authorizedPackage.ToArray());
        var entry = archive.Entries.FirstOrDefault(item => !item.Directory && item.Path == DocumentPart);
        if (entry is null || entry.Size is <= 0 or > MaximumXmlBytes ||
            archive.ReadEntry(DocumentPart, out var xml, token) != LocalArchiveEntryResult.Available) throw Invalid();

        using var member = new MemoryStream(xml.ToArray(), writable: false);
        using var reader = XmlReader.Create(member, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumXmlBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        var ancestors = new string?[41];
        var paragraphs = new List<string>();
        var paragraph = new StringBuilder();
        var selectedDepth = -1;
        var textDepth = -1;
        var nodes = 0;
        var body = false;
        var root = false;
        var seen = 0;
        var total = 0;
        try
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var depth = reader.Depth;
                if (++nodes > MaximumNodes || depth > 40 || reader.AttributeCount > 64) throw Invalid();
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (textDepth >= 0) throw Invalid();
                    var name = reader.NamespaceURI == Word ? reader.LocalName : null;
                    ancestors[depth] = name;
                    if (depth == 0)
                    {
                        if (root || name != "document") throw Invalid();
                        root = true;
                    }
                    if (depth == 1 && name == "body")
                    {
                        if (body) throw Invalid();
                        body = true;
                    }
                    if (name == "p" && IsBodyParagraph(ancestors, depth))
                    {
                        if (seen == MaximumParagraphs) throw Invalid();
                        seen++;
                        selectedDepth = depth;
                        if (reader.IsEmptyElement) FinishParagraph();
                    }
                    if (selectedDepth >= 0 && depth == selectedDepth + 2 && ancestors[depth - 1] == "r")
                    {
                        if (name == "tab") Append("\t");
                        else if (name == "br") Append("\n");
                        else if (name == "t" && !reader.IsEmptyElement) textDepth = depth;
                    }
                }
                else if (reader.NodeType == XmlNodeType.EndElement)
                {
                    if (depth == textDepth) textDepth = -1;
                    if (depth == selectedDepth) FinishParagraph();
                }
                else if (textDepth >= 0 && depth == textDepth + 1 && reader.NodeType is
                    XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    Append(reader.Value);
                }
            }
        }
        catch (XmlException error) { throw Invalid(error); }
        if (!root || !body) throw Invalid();
        token.ThrowIfCancellationRequested();
        return new(Array.AsReadOnly(paragraphs.ToArray()));

        void Append(string text)
        {
            if (text.Length > MaximumParagraphCharacters - paragraph.Length ||
                text.Length > MaximumSnapshotCharacters - total) throw Invalid();
            paragraph.Append(text);
            total += text.Length;
        }

        void FinishParagraph()
        {
            paragraphs.Add(paragraph.ToString());
            paragraph.Clear();
            selectedDepth = -1;
        }
    }

    private static bool IsBodyParagraph(string?[] ancestors, int depth) =>
        ancestors[1] == "body" && (depth == 2 || depth == 5 &&
            ancestors[2] == "tbl" && ancestors[3] == "tr" && ancestors[4] == "tc");

    private static InvalidDataException Invalid(Exception? cause = null) =>
        new("Unable to read the requested DOCX text section.", cause);
}
