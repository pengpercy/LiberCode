using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Orchestration;

/// <summary>Restores named web links from a small, inert clipboard fragment, or leaves plain text authoritative.</summary>
public static class ComposerNamedLinksPaste
{
    public const int MaximumPlainLength = 16_384;
    private const int MaximumFragmentLength = 32_768;
    private const int MaximumDepth = 10;

    public static string? TryRestore(string? plain, string? html)
    {
        if (plain is not { Length: > 0 and <= MaximumPlainLength } ||
            html is not { Length: > 0 and <= MaximumFragmentLength }) return null;

        XElement root;
        try
        {
            using var input = new StringReader("<clipboard>" + html + "</clipboard>");
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumFragmentLength + 32, MaxCharactersFromEntities = 0
            });
            root = XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException) { return null; }

        var projected = new StringBuilder(plain.Length);
        var markdown = new StringBuilder(plain.Length);
        var namedCount = 0;
        var paragraphs = root.Elements().Any(element => element.Name == "p");
        if (paragraphs)
        {
            var first = true;
            foreach (var node in root.Nodes())
            {
                if (node is XText whitespace && node is not XCData && string.IsNullOrWhiteSpace(whitespace.Value)) continue;
                if (node is not XElement element || element.Name != "p" || element.HasAttributes) return null;
                if (!first) { projected.Append("\n\n"); markdown.Append("\n\n"); }
                first = false;
                if (!WriteInline(element.Nodes(), projected, markdown, 0, allowAnchors: true, ref namedCount)) return null;
            }
        }
        else if (!WriteInline(root.Nodes(), projected, markdown, 0, allowAnchors: true, ref namedCount)) return null;

        return namedCount > 0 && markdown.Length <= MaximumPlainLength &&
            string.Equals(projected.ToString(), plain, StringComparison.Ordinal) ? markdown.ToString() : null;
    }

    private static bool WriteInline(IEnumerable<XNode> nodes, StringBuilder projected, StringBuilder markdown,
        int depth, bool allowAnchors, ref int namedCount)
    {
        if (depth > MaximumDepth) return false;
        foreach (var node in nodes)
        {
            if (node is XText text && node is not XCData)
            {
                // Existing Markdown around a pasted link can change its meaning
                // (for example, an image marker immediately before an anchor).
                // Restore only ordinary text surroundings, not those ambiguous cases.
                if (allowAnchors && text.Value.AsSpan().IndexOfAny("![]`\\<>*_~".AsSpan()) >= 0) return false;
                projected.Append(text.Value);
                markdown.Append(text.Value);
                continue;
            }
            if (node is not XElement element || element.Name.Namespace != XNamespace.None) return false;
            if (element.Name.LocalName is "strong" or "b" or "em" or "i")
            {
                if (element.HasAttributes ||
                    !WriteInline(element.Nodes(), projected, markdown, depth + 1, allowAnchors, ref namedCount)) return false;
                continue;
            }
            if (!allowAnchors || element.Name != "a" || element.Attributes().SingleOrDefaultSafe() is not { Name.LocalName: "href" } href ||
                href.Name.Namespace != XNamespace.None || !TryPublicWebDestination(href.Value)) return false;

            var label = new StringBuilder();
            if (!WriteInline(element.Nodes(), label, new StringBuilder(), depth + 1, allowAnchors: false, ref namedCount))
                return false;
            var visible = label.ToString();
            if (visible.Length is 0 or > 512 || visible != visible.Trim() ||
                visible.Any(ch => char.IsControl(ch) || ch is '[' or ']' or '`' or '\\')) return false;
            projected.Append(visible);
            // Do not change bare addresses even when the HTML destination is normalized.
            if (HasWebPrefix(visible))
            {
                markdown.Append(visible);
                continue;
            }
            if (++namedCount > 32) return false;
            markdown.Append('[');
            foreach (var ch in visible)
            {
                if (ch is '\\' or '[' or ']' or '`' or '*' or '_' or '~' or '<' or '&') markdown.Append('\\');
                markdown.Append(ch);
            }
            markdown.Append("](");
            // Keep only destinations that the native literal Markdown reader can round-trip as-is.
            markdown.Append(href.Value);
            markdown.Append(')');
        }
        return true;
    }

    private static bool HasWebPrefix(string value) =>
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    private static bool TryPublicWebDestination(string value) =>
        value.Length is > 0 and <= 2048 && HasWebPrefix(value) &&
        !value.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) ||
            ch is '\\' or '<' or '>' or '"' or '\'' or '(' or ')' or '[' or ']' or '&') &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsWellFormedOriginalString() &&
        uri is { Scheme: "http" or "https", UserInfo.Length: 0, Host.Length: > 0 } &&
        !uri.Host.TrimEnd('.').Equals("app.t3.codes", StringComparison.OrdinalIgnoreCase);

    private static XAttribute? SingleOrDefaultSafe(this IEnumerable<XAttribute> attributes)
    {
        using var values = attributes.GetEnumerator();
        if (!values.MoveNext()) return null;
        var value = values.Current;
        return values.MoveNext() ? null : value;
    }
}
