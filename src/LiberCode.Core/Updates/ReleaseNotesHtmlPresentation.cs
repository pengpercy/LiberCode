using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Updates;

public static partial class ReleaseNotesPresentation
{
    /// <summary>Recognizes the canonical GitHub changes envelope and returns inert plain text.</summary>
    public static string? VisibleGitHubHtml(string notes)
    {
        if (notes.Length > 131_072 || !notes.AsSpan().TrimStart().StartsWith("<h2", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            // Only well-formed fragments are eligible. Never resolve entities, URLs, or external resources.
            using var input = new StringReader("<release>" + notes + "</release>");
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 132_000,
            });
            var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root;
            if (root is null) return null;
            var sections = root.Elements().ToArray();
            if (sections.Length < 2 || HasNonWhitespaceText(root) || !HasName(sections[0], "h2") ||
                sections[0].HasElements || sections[0].Value.Trim() is not ("What's Changed" or "Whats Changed") ||
                !HasName(sections[1], "ul") || HasNonWhitespaceText(sections[1]))
                return null;

            if (sections.Length > 2 && !IsGitHubFooter(sections[2])) return null;

            var items = new Queue<string>(8);
            foreach (var item in sections[1].Elements())
            {
                if (!HasName(item, "li") || item.Descendants().Any(inline => inline.Ancestors().Skip(6).Any() ||
                    !(HasName(inline, "a") || HasName(inline, "code") || HasName(inline, "strong") ||
                      HasName(inline, "em") || HasName(inline, "b") || HasName(inline, "i"))))
                    return null;

                var text = string.Join(' ', item.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (text.Length == 0) continue;
                if (text.Length > 220)
                {
                    var cutoff = char.IsHighSurrogate(text[216]) ? 216 : 217;
                    text = text[..cutoff].TrimEnd() + "...";
                }

                if (items.Count == 8) items.Dequeue();
                items.Enqueue(text);
            }

            return items.Count == 0 ? null : string.Join('\n', items.Reverse().Select(item => "• " + item));
        }
        catch (XmlException) { return null; }
    }

    private static bool IsGitHubFooter(XElement element) =>
        HasName(element, "h2") && !element.HasElements &&
            element.Value.Trim() is "New Contributors" or "Full Changelog" ||
        HasName(element, "p") && element.Elements().FirstOrDefault() is { } label &&
            HasName(label, "strong") && !label.HasElements && label.Value.Trim() == "Full Changelog";

    private static bool HasName(XElement element, string name) =>
        element.Name.Namespace == XNamespace.None && element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool HasNonWhitespaceText(XElement element) =>
        element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value));
}
