using System.Xml;
using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Preview;

/// <summary>Only bounded, inert basic shapes in the existing sent attachment store. This is not a generic SVG editor.</summary>
public static class StaticSvgAttachmentPreview
{
    public const int MaximumBytes = 256 * 1024;
    private const string Svg = "http://www.w3.org/2000/svg";

    public static byte[]? ReadOwnedSnapshot(MessageAttachment attachment, string snapshotRoot)
    {
        if (!AttachmentImagePolicy.IsSvgPreviewHint(attachment.Name, attachment.MimeType) ||
            SentAttachmentPresentation.Inspect(attachment, snapshotRoot) is not
                { Status: SentAttachmentStatus.Available, LocalPath: { } path, SizeBytes: > 0 and <= MaximumBytes })
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > MaximumBytes) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) return null;
            return HasOnlyPassiveShapes(bytes) ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                                     NotSupportedException or XmlException)
        {
            return null;
        }
    }

    // The caller owns this immutable draft stream. Recheck the exact counted
    // and hashed snapshot before any SVG parser sees it, including after Retry.
    public static byte[]? ReadOwnedDraft(Stream stream, long expectedBytes, string expectedSha256)
    {
        if (expectedBytes is <= 0 or > MaximumBytes) return null;
        try
        {
            if (stream.Length != expectedBytes) return null;
            var bytes = new byte[(int)expectedBytes];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),
                    expectedSha256, StringComparison.OrdinalIgnoreCase)) return null;
            return HasOnlyPassiveShapes(bytes) ? bytes : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                                     NotSupportedException or XmlException)
        {
            return null;
        }
    }

    private static bool HasOnlyPassiveShapes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumBytes * 2,
            IgnoreComments = true
        });
        var elementCount = 0;
        while (reader.Read())
        {
            if (reader.NodeType is XmlNodeType.ProcessingInstruction or XmlNodeType.EntityReference or XmlNodeType.CDATA)
                return false;
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (++elementCount > 512 || reader.Depth > 32 || reader.NamespaceURI != Svg ||
                (reader.Depth == 0 ? reader.LocalName != "svg" : reader.LocalName is not
                    ("g" or "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "title" or "desc")))
                return false;

            while (reader.MoveToNextAttribute())
            {
                if (reader.Name == "xmlns" && reader.Depth == 1 && reader.Value == Svg) continue;
                if (reader.NamespaceURI.Length > 0 || reader.LocalName is not
                    ("width" or "height" or "viewBox" or "preserveAspectRatio" or "version" or "x" or "y" or
                     "x1" or "y1" or "x2" or "y2" or "cx" or "cy" or "r" or "rx" or "ry" or "d" or "points" or
                     "transform" or "fill" or "fill-rule" or "fill-opacity" or "stroke" or "stroke-width" or
                     "stroke-linecap" or "stroke-linejoin" or "stroke-miterlimit" or "stroke-opacity" or
                     "stroke-dasharray" or "stroke-dashoffset" or "opacity"))
                    return false;

                // No CSS, even in presentation attributes: remove all paths to
                // URL values/CSS escaping before invoking the static renderer.
                var value = reader.Value.AsSpan();
                if (value.Length > 32 * 1024 || value.Contains("url", StringComparison.OrdinalIgnoreCase) ||
                    value.IndexOfAny(':', '\\', '@') >= 0 || value.Contains(';'))
                    return false;
            }
            reader.MoveToElement();
        }
        return elementCount > 0;
    }
}
