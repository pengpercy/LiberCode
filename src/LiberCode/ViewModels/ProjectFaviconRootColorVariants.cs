using System.Text;
using System.Xml;
using System.Xml.Linq;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

// The conventional local SVG badge admits exactly one inert root-stroke
// color metadata grammar. It is not a general stylesheet or SVG parser
// policy; only the resulting two validated literal shapes reach Skia.
internal static class ProjectFaviconRootColorVariants
{
    internal const int MaximumBytes = 64 * 1024;
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string ColorPrefix = ":root{color:";
    private const string DarkSeparator = "}@media(prefers-color-scheme:dark){:root{color:";
    private const string ColorSuffix = "}}";

    internal static bool TryPrepare(byte[] bytes, out byte[] light, out byte[] dark)
    {
        light = [];
        dark = [];
        if (bytes.Length is <= 0 or > MaximumBytes) return false;
        // This initial grammar requires canonical printable ASCII in UTF-8.
        // No entity decoding or XML attribute whitespace normalization can
        // alter its literal path or stylesheet source.
        foreach (var value in bytes)
            if (value is < 0x20 or > 0x7e || value == (byte)'&') return false;

        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumBytes,
                IgnoreComments = false,
                IgnoreProcessingInstructions = false,
                IgnoreWhitespace = false
            };
            // Reject deep/wide or nonliteral markup before building any
            // tree. Both readers use the same bounded in-memory snapshot.
            var elements = 0;
            using (var preflight = XmlReader.Create(input, settings))
            {
                while (preflight.Read())
                {
                    if (preflight.Depth > 2 || preflight.NodeType is not
                        (XmlNodeType.Element or XmlNodeType.EndElement or XmlNodeType.Text) ||
                        preflight.NodeType == XmlNodeType.Element && ++elements > 3)
                        return false;
                }
            }
            if (elements != 3) return false;
            input.Position = 0;
            using var reader = XmlReader.Create(input, settings);
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            XNamespace svg = SvgNamespace;
            if (document.Declaration is not null ||
                document.Nodes().ToArray() is not [XElement root] || root.Name != svg + "svg" ||
                root.GetDefaultNamespace() != svg || root.Attributes().Count() != 5 ||
                root.Attributes().Any(attribute =>
                    attribute.Name == "xmlns" ? attribute.Value != SvgNamespace :
                    attribute.Name.NamespaceName.Length != 0 || attribute.Name.LocalName is not
                        ("viewBox" or "fill" or "stroke" or "stroke-width")) ||
                root.Attribute("viewBox") is null || root.Attribute("stroke-width") is null ||
                (string?)root.Attribute("fill") != "none" || (string?)root.Attribute("stroke") != "currentColor" ||
                root.Nodes().ToArray() is not [XElement style, XElement path] ||
                style.Name != svg + "style" || style.HasAttributes ||
                style.Nodes().ToArray() is not [XText rule] || rule.GetType() != typeof(XText) ||
                path.Name != svg + "path" || path.Attributes().Count() != 1 ||
                path.Attribute("d") is not { } data || string.IsNullOrWhiteSpace(data.Value) ||
                path.Nodes().Any() || !ReadColors(rule.Value, out var lightColor, out var darkColor))
                return false;

            style.Remove();
            root.SetAttributeValue("stroke", lightColor);
            var literalLight = Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
            root.SetAttributeValue("stroke", darkColor);
            var literalDark = Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
            // Reuse the existing static workspace geometry budget for both
            // literal byte documents before invoking the unchanged renderer.
            if (StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(literalLight) is null ||
                StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(literalDark) is null) return false;
            light = literalLight;
            dark = literalDark;
            return true;
        }
        catch (Exception error) when (error is XmlException or ArgumentException or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    private static bool ReadColors(string value, out string light, out string dark)
    {
        light = dark = "";
        const int colorLength = 7;
        var darkStart = ColorPrefix.Length + colorLength + DarkSeparator.Length;
        if (value.Length != darkStart + colorLength + ColorSuffix.Length ||
            !value.StartsWith(ColorPrefix, StringComparison.Ordinal) ||
            !value.AsSpan(ColorPrefix.Length + colorLength, DarkSeparator.Length).SequenceEqual(DarkSeparator) ||
            !value.EndsWith(ColorSuffix, StringComparison.Ordinal))
            return false;
        var lightSpan = value.AsSpan(ColorPrefix.Length, colorLength);
        var darkSpan = value.AsSpan(darkStart, colorLength);
        if (!IsLiteralHex(lightSpan) || !IsLiteralHex(darkSpan)) return false;
        light = lightSpan.ToString();
        dark = darkSpan.ToString();
        return true;
    }

    private static bool IsLiteralHex(ReadOnlySpan<char> color)
    {
        if (color.Length != 7 || color[0] != '#') return false;
        foreach (var value in color[1..])
            if (!char.IsAsciiHexDigit(value)) return false;
        return true;
    }
}
