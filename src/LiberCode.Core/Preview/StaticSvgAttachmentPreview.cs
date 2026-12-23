using System.Xml;
using System.Globalization;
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

    // The workspace inspector already verified and read this complete local snapshot.
    // Do not reopen a pathname or decode/re-encode XML before validating it.
    public static byte[]? ValidateCapturedWorkspaceBytes(byte[] bytes)
    {
        if (bytes.Length is <= 0 or > MaximumBytes) return null;
        try { return HasOnlyPassiveShapes(bytes, workspaceGeometry: true) ? bytes : null; }
        catch (Exception error) when (error is IOException or ArgumentException or
                                     NotSupportedException or XmlException) { return null; }
    }

    private static bool HasOnlyPassiveShapes(byte[] bytes, bool workspaceGeometry = false)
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
        var geometryBudget = 8192;
        while (reader.Read())
        {
            if (reader.NodeType is XmlNodeType.ProcessingInstruction or XmlNodeType.EntityReference or XmlNodeType.CDATA)
                return false;
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (++elementCount > 512 || reader.Depth > 32 || reader.NamespaceURI != Svg ||
                (reader.Depth == 0 ? reader.LocalName != "svg" : reader.LocalName is not
                    ("g" or "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "title" or "desc")))
                return false;

            var root = reader.Depth == 0;
            var hasWidth = false;
            var hasHeight = false;
            var hasViewBox = false;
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
                if (workspaceGeometry)
                {
                    if (!SafeWorkspaceGeometry(reader.LocalName, value, root, ref geometryBudget)) return false;
                    if (root)
                    {
                        hasWidth |= reader.LocalName == "width";
                        hasHeight |= reader.LocalName == "height";
                        hasViewBox |= reader.LocalName == "viewBox";
                    }
                }
            }
            if (workspaceGeometry && root && !(hasViewBox || hasWidth && hasHeight)) return false;
            reader.MoveToElement();
        }
        return elementCount > 0;
    }

    // Files may open arbitrary local SVGs. Limit this additional surface to
    // simple finite literal geometry before Skia sees it. Complex transforms,
    // units and ambiguous geometry still have the original editable source.
    private static bool SafeWorkspaceGeometry(string name, ReadOnlySpan<char> value, bool root, ref int budget)
    {
        var commands = "";
        var minCount = 1;
        var maxCount = 1;
        var positive = false;
        var nonnegative = false;
        var unitInterval = false;
        switch (name)
        {
            case "width": case "height":
                positive = root;
                nonnegative = true;
                break;
            case "opacity": case "fill-opacity": case "stroke-opacity":
                unitInterval = true; nonnegative = true;
                break;
            case "r": case "rx": case "ry": case "stroke-width": case "stroke-miterlimit":
                nonnegative = true;
                break;
            case "x": case "y": case "x1": case "x2": case "y1": case "y2":
            case "cx": case "cy": case "stroke-dashoffset":
                break;
            case "viewBox":
                minCount = maxCount = 4;
                break;
            case "points":
                minCount = 2; maxCount = 8192;
                break;
            case "d":
                commands = "MmZzLlHhVvCcSsQqTtAa";
                maxCount = 8192;
                break;
            case "stroke-dasharray":
                // Even a finite tiny dash interval can force an enormous
                // derived dash count in the native renderer.
                return value.Trim().SequenceEqual("none");
            case "transform":
                // A bounded literal translation cannot multiply geometry at
                // nested levels. Other transforms stay in source-only mode.
                value = value.Trim();
                if (!value.StartsWith("translate(", StringComparison.Ordinal) || !value.EndsWith(")", StringComparison.Ordinal))
                    return false;
                value = value[10..^1]; maxCount = 2;
                break;
            default:
                return true;
        }
        Span<double> first = stackalloc double[4];
        var count = 0;
        for (var index = 0; index < value.Length;)
        {
            if (char.IsWhiteSpace(value[index]) || value[index] == ',') { index++; continue; }
            if (--budget < 0) return false;
            if (commands.Contains(value[index])) { index++; continue; }
            var start = index;
            if (value[index] is '+' or '-') index++;
            var digits = 0;
            while (index < value.Length && char.IsAsciiDigit(value[index])) { index++; digits++; }
            if (index < value.Length && value[index] == '.')
            {
                index++;
                while (index < value.Length && char.IsAsciiDigit(value[index])) { index++; digits++; }
            }
            if (digits == 0) return false;
            if (index < value.Length && value[index] is 'e' or 'E')
            {
                index++;
                if (index < value.Length && value[index] is '+' or '-') index++;
                var exponent = index;
                while (index < value.Length && char.IsAsciiDigit(value[index])) index++;
                if (index == exponent) return false;
            }
            if (!double.TryParse(value[start..index], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ||
                !double.IsFinite(number) || Math.Abs(number) > 32768 || positive && number < 1.0 / 1024 ||
                nonnegative && number < 0 || unitInterval && number > 1 || count >= maxCount) return false;
            if (count < first.Length) first[count] = number;
            count++;
        }
        return count >= minCount && (name != "viewBox" || first[2] >= 1.0 / 1024 && first[3] >= 1.0 / 1024) &&
            (name != "points" || count % 2 == 0);
    }
}
