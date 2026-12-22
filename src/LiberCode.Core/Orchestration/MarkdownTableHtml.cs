using System.Globalization;
using System.Net;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Clipboard representation of already rendered, visible Markdown table labels.</summary>
public static class MarkdownTableHtml
{
    public static (string Html, string Plain) Serialize(IEnumerable<IEnumerable<string>> rows, IReadOnlyList<string> separators) =>
        Serialize(rows, separators, firstRowIsHeader: true);

    public static (string Html, string Plain) Serialize(IEnumerable<IEnumerable<string>> rows, IReadOnlyList<string> separators,
        bool firstRowIsHeader)
    {
        var text = new StringBuilder();
        var html = new StringBuilder(firstRowIsHeader ? "<table dir=\"ltr\">\n  <thead>\n" :
            "<table dir=\"ltr\">\n  <tbody>\n");
        var first = true;
        foreach (var values in rows)
        {
            if (!first) text.Append('\n');
            html.Append("    <tr>");
            var tag = first && firstRowIsHeader ? "th" : "td";
            var column = 0;
            foreach (var value in values)
            {
                var normal = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (column > 0) text.Append('\t');
                text.Append(normal);
                var alignment = column < separators.Count ? Alignment(separators[column]) : "left";
                html.Append('<').Append(tag).Append(" align=\"").Append(alignment).Append("\">")
                    .Append(WebUtility.HtmlEncode(normal)).Append("</").Append(tag).Append('>');
                column++;
            }
            html.Append("</tr>\n");
            if (!first) continue;
            first = false;
            if (firstRowIsHeader) html.Append("  </thead>\n  <tbody>\n");
        }
        if (first && firstRowIsHeader) html.Append("  </thead>\n  <tbody>\n");
        return (html.Append("  </tbody>\n</table>").ToString(), text.ToString());
    }

    private static string Alignment(string cell)
    {
        var trimmed = cell.AsSpan().Trim();
        return trimmed.EndsWith(":") ? trimmed.StartsWith(":") ? "center" : "right" : "left";
    }

    public static string EncodeWindowsClipboard(string fragment)
    {
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        static string Header(int start, int end, int from, int to) => string.Create(CultureInfo.InvariantCulture,
            $"Version:1.0\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{from:D10}\r\nEndFragment:{to:D10}\r\n");
        var startHtml = Header(0, 0, 0, 0).Length;
        var startFragment = startHtml + prefix.Length; // Header and wrappers are ASCII.
        var endFragment = checked(startFragment + Encoding.UTF8.GetByteCount(fragment));
        var endHtml = checked(endFragment + suffix.Length);
        return Header(startHtml, endHtml, startFragment, endFragment) + prefix + fragment + suffix;
    }
}
