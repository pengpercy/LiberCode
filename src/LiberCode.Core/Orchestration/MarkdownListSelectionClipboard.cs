using System.Globalization;
using System.Net;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>A whole visible list item with rendered parent markers, or a plain paragraph.</summary>
public sealed record MarkdownListSelectionPiece(string Text, int?[]? Ordinals);

public static class MarkdownListSelectionClipboard
{
    public static (string Text, string Html)? Format(IReadOnlyList<MarkdownListSelectionPiece> pieces)
    {
        if (pieces.Count is 0 or > 128 || !pieces.Any(piece => piece.Ordinals is not null) ||
            pieces.Any(piece => !Plain(piece.Text) || piece.Ordinals is { Length: 0 or > 8 } ||
                piece.Ordinals?.Any(number => number is < 0 or > 999_999_999) == true) ||
            pieces.Sum(piece => piece.Text.Length) > 32768) return null;
        // A sole nested fragment can stand in empty ancestor items, as in a
        // selection beginning in a nested item. Do not invent ancestors for
        // mixed selected-depth ranges that the native view hasn't modeled.
        if (pieces.Any(piece => piece.Ordinals is { Length: > 1 }) &&
            pieces.Count(piece => piece.Ordinals is not null) != 1) return null;

        var text = new StringBuilder();
        var html = new StringBuilder();
        for (var i = 0; i < pieces.Count;)
        {
            var piece = pieces[i];
            if (i > 0) text.Append("\n\n");
            if (piece.Ordinals is not { } ordinals)
            {
                text.Append(Escape(piece.Text));
                html.Append("<p>").Append(WebUtility.HtmlEncode(piece.Text)).Append("</p>");
                i++;
                continue;
            }

            if (ordinals.Length > 1)
            {
                foreach (var ordinal in ordinals)
                {
                    OpenList(html, ordinal);
                    html.Append("<li>");
                    AppendMarker(text, ordinal);
                }
                text.Append(Escape(piece.Text));
                html.Append(WebUtility.HtmlEncode(piece.Text));
                for (var n = ordinals.Length - 1; n >= 0; n--) CloseList(html.Append("</li>"), ordinals[n]);
                i++;
                continue;
            }

            var numbered = ordinals[0].HasValue;
            OpenList(html, ordinals[0]);
            var first = true;
            while (i < pieces.Count && pieces[i].Ordinals is { Length: 1 } item && item[0].HasValue == numbered)
            {
                if (!first) text.Append('\n');
                AppendMarker(text, item[0]);
                text.Append(Escape(pieces[i].Text));
                html.Append("<li");
                if (item[0] is { } value) html.Append(" value=\"").Append(value.ToString(CultureInfo.InvariantCulture)).Append('"');
                html.Append('>').Append(WebUtility.HtmlEncode(pieces[i].Text)).Append("</li>");
                first = false;
                i++;
            }
            CloseList(html, ordinals[0]);
        }
        return (text.ToString(), html.ToString());
    }

    /// <summary>Only a whole visible item/paragraph slice of simple authored user text.</summary>
    public static (string Text, string Html)? FormatAuthored(string source, int first, int end)
    {
        if (source.Length > 32768 || first < 0 || end <= first || end > source.Length || source.Contains('\r')) return null;
        var rows = source.Split('\n');
        if (rows.Length > 128) return null;
        var offset = 0;
        var pieces = new List<MarkdownListSelectionPiece>();
        foreach (var row in rows)
        {
            var lineStart = offset;
            offset += row.Length + 1;
            if (row.Length == 0) continue;
            if (lineStart >= end) break;
            if (!Plain(row)) return null;
            var marker = TranscriptMarkdown.ListMarker(row);
            if (marker is { Indent: not 0 }) return null;
            var body = marker?.Text ?? row;
            if (!Plain(body) || !row.EndsWith(body, StringComparison.Ordinal)) return null;
            var contentStart = lineStart + row.Length - body.Length;
            var lineEnd = lineStart + row.Length;
            if (lineEnd <= first) continue;
            if (end < lineEnd || first >= lineStart && first != lineStart && first != contentStart) return null;
            pieces.Add(new(body, marker is { } item ? [item.Number] : null));
        }
        return Format(pieces);
    }

    private static bool Plain(string text) => text.Length is > 0 and <= 4096 &&
        text.Trim() == text && !text.Any(c => char.IsControl(c) || c is '`' or '[' or '<' or '*' or '_' or '~' or '\\') &&
        // Do not infer unsupported interpreted blocks from authored plain text.
        text[0] is not ('#' or '>' or '!');
    private static string Escape(string plain) => plain.Replace("&", "&amp;", StringComparison.Ordinal);

    private static void OpenList(StringBuilder html, int? ordinal)
    {
        if (ordinal is { } value) html.Append("<ol start=\"").Append(value.ToString(CultureInfo.InvariantCulture)).Append("\">");
        else html.Append("<ul>");
    }

    private static void CloseList(StringBuilder html, int? ordinal) => html.Append(ordinal.HasValue ? "</ol>" : "</ul>");
    private static void AppendMarker(StringBuilder text, int? ordinal)
    {
        if (ordinal is { } value) text.Append(value.ToString(CultureInfo.InvariantCulture)).Append(". ");
        else text.Append("- ");
    }
}
