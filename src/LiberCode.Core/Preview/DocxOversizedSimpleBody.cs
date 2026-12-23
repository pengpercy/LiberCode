using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace LiberCode.Core.Preview;

/// <summary>Oversized standalone Word body: strictly bounded, plain paragraph
/// prefix, with the entire discarded tail validated before returning. No DOM,
/// external parts, styling, links, media, or reconstruction of the package.</summary>
internal static class DocxOversizedSimpleBody
{
    internal const int MaximumBytes = 7 * 1024 * 1024;
    private const int MaximumNodes = 1_500_000;
    private const int MaximumParagraphs = 200_000;
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";

    internal static (IReadOnlyList<DocxPreviewLine> Lines, bool Truncated) Read(ReadOnlyMemory<byte> xml, int maximumLines,
        int maximumTextCharacters, int maximumParagraphCharacters, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (xml.Length is 0 or > MaximumBytes ||
            !MemoryMarshal.TryGetArray(xml, out var slice) || slice.Array is null) throw Invalid();
        // The validated ZIP member is our bounded, private byte snapshot.
        // Read it directly rather than copying it or building a DOM.
        using var stream = new MemoryStream(slice.Array, slice.Offset, slice.Count, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Document,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumBytes,
            IgnoreComments = false,
            IgnoreProcessingInstructions = false,
        });
        var lines = new List<DocxPreviewLine>();
        var caption = new StringBuilder();
        var chunk = new char[4096];
        var nodes = 0;
        var paragraphs = 0;
        var total = 0;
        var truncated = false;
        try
        {
            if (!NextTag()) throw Invalid();
            if (reader.NodeType == XmlNodeType.XmlDeclaration && !NextTag()) throw Invalid();
            if (!Element("document", 0) || reader.IsEmptyElement || !RootNamespace()) throw Invalid();
            if (!NextTag() || !OrdinaryStart("body", 1)) throw Invalid();
            if (!NextTag()) throw Invalid();
            while (Element("p", 2))
            {
                if (++paragraphs > MaximumParagraphs || !OrdinaryStart("p", 2) ||
                    !NextTag() || !OrdinaryStart("r", 3) ||
                    !NextTag() || !Element("t", 4) || reader.AttributeCount != 0) throw Invalid();
                var count = 0;
                caption.Clear();
                if (!reader.IsEmptyElement)
                {
                    while (ReadNode() && reader.NodeType is XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                    {
                        if (reader.Depth != 5) throw Invalid();
                        int read;
                        while ((read = reader.ReadValueChunk(chunk, 0, chunk.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (read > maximumParagraphCharacters - count) throw Invalid();
                            count += read;
                            if (!truncated) caption.Append(chunk, 0, read);
                        }
                    }
                    if (!End("t", 4)) throw Invalid();
                }
                if (!NextTag() || !End("r", 3) || !NextTag() || !End("p", 2)) throw Invalid();

                if (!truncated && count != 0)
                {
                    if (lines.Count == maximumLines || count > maximumTextCharacters - total)
                        truncated = true;
                    else
                    {
                        total += count;
                        lines.Add(new(caption.ToString(), false, null, null));
                    }
                }
                // Keep reading even when the display prefix is full. Unknown
                // tail content, invalid XML and cancellation cannot produce
                // an apparently usable partial document.
                if (!NextTag()) throw Invalid();
            }
            if (Element("sectPr", 2))
            {
                if (reader.AttributeCount != 0) throw Invalid();
                if (!reader.IsEmptyElement)
                {
                    var size = false;
                    var margins = false;
                    if (!NextTag()) throw Invalid();
                    while (!End("sectPr", 2))
                    {
                        if (Element("pgSz", 3) && !size && reader.IsEmptyElement && Scalars(size: true))
                            size = true;
                        else if (Element("pgMar", 3) && !margins && reader.IsEmptyElement && Scalars(size: false))
                            margins = true;
                        else throw Invalid();
                        if (!NextTag()) throw Invalid();
                    }
                }
                if (!NextTag()) throw Invalid();
            }
            if (!End("body", 1) || !NextTag() || !End("document", 0) || NextTag() || paragraphs == 0)
                throw Invalid();
        }
        catch (XmlException error) { throw Invalid(error); }
        token.ThrowIfCancellationRequested();
        return (lines.AsReadOnly(), truncated);

        bool ReadNode()
        {
            token.ThrowIfCancellationRequested();
            if (!reader.Read()) return false;
            if (++nodes > MaximumNodes || reader.Depth > 5 || reader.AttributeCount > 4) throw Invalid();
            return true;
        }

        bool NextTag()
        {
            while (ReadNode())
                if (reader.NodeType != XmlNodeType.Whitespace) return true;
            return false;
        }

        bool Element(string name, int depth) => reader.NodeType == XmlNodeType.Element &&
            reader.Depth == depth && reader.NamespaceURI == Word && reader.LocalName == name;
        bool End(string name, int depth) => reader.NodeType == XmlNodeType.EndElement &&
            reader.Depth == depth && reader.NamespaceURI == Word && reader.LocalName == name;
        bool OrdinaryStart(string name, int depth) => Element(name, depth) && !reader.IsEmptyElement &&
            reader.AttributeCount == 0;

        bool RootNamespace()
        {
            if (reader.AttributeCount != 1) return false;
            var prefix = reader.Prefix;
            if (!reader.MoveToFirstAttribute()) return false;
            var valid = reader.NamespaceURI == Xmlns && reader.Value == Word &&
                (prefix.Length == 0 ? reader.Name == "xmlns" : reader.Prefix == "xmlns" && reader.LocalName == prefix);
            reader.MoveToElement();
            return valid;
        }

        bool Scalars(bool size)
        {
            if (reader.AttributeCount == 0 || !reader.MoveToFirstAttribute()) return false;
            var fields = 0;
            do
            {
                if (reader.NamespaceURI != Word) return false;
                var field = (size, reader.LocalName) switch
                {
                    (true, "w") => 1, (true, "h") => 2, (true, "orient") => 4,
                    (false, "top") => 1, (false, "left") => 2, (false, "bottom") => 4, (false, "right") => 8,
                    _ => 0
                };
                if (field == 0 || (fields & field) != 0) return false;
                fields |= field;
                if (size && field == 4)
                {
                    if (reader.Value is not ("portrait" or "landscape")) return false;
                }
                else if (reader.Value.Length > 6 ||
                    !int.TryParse(reader.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    value < (size ? 1 : 0) || value > 100_000) return false;
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
            return size ? (fields & 3) == 3 : fields == 15;
        }
    }

    private static InvalidDataException Invalid(Exception? inner = null) =>
        new("Invalid, unsupported, or over-limit Word document preview.", inner);
}
