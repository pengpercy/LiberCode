// Adapts Codex citation display rules from T3 Code, 15a3ce8; see docs/test-parity/t3-license.txt.
using System.Globalization;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    internal const string CodexCitationPrefix = ":codex-file-citation{";

    public readonly record struct CodexFileCitation(string Path, string Label, string? Href, string? LocalDestination, int End);

    public static bool TryReadCodexFileCitation(string text, int start, out CodexFileCitation citation)
    {
        citation = default;
        if ((uint)start >= (uint)text.Length || (start > 0 && text[start - 1] == ':') ||
            !text.AsSpan(start).StartsWith(CodexCitationPrefix, StringComparison.Ordinal) || IsEscaped(text, start)) return false;
        var end = start + Math.Min(8192, text.Length - start);
        var i = start + CodexCitationPrefix.Length;
        string? path = null, line = null;
        var closed = false;
        for (var count = 0; count <= 24 && i < end; count++)
        {
            Space();
            if (i >= end) break;
            if (text[i] == '}') { i++; closed = true; break; }
            var keyAt = i;
            while (i < end && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '_' or '-')) i++;
            if (i == keyAt) return false;
            var key = text[keyAt..i];
            Space();
            if (i >= end || text[i++] != '=') return false;
            Space();
            if (i >= end || text[i] is not ('"' or '\'')) return false;
            var quote = text[i++];
            var value = new StringBuilder();
            while (i < end && text[i] != quote)
            {
                var current = text[i++];
                if (char.IsControl(current)) return false;
                if (current == '\\' && i < end && text[i] == quote) current = text[i++];
                if (value.Length >= 4096) return false;
                value.Append(current);
            }
            if (i >= end) return false;
            i++;
            if (i < end && text[i] is not (' ' or '\t' or '}')) return false;
            if (key == "path") { if (path is not null) return false; path = value.ToString(); }
            if (key == "line_range_start") { if (line is not null) return false; line = value.ToString(); }
            // purpose, git_url, line_range_end and unknown metadata never grant access.
        }
        if (!closed || string.IsNullOrWhiteSpace(path)) return false;
        var isFileUrl = path.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        var isDrive = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '/' or '\\';
        var isNetwork = MarkdownFileLinks.IsNetwork(path);
        var isWeb = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        var labelPath = (isFileUrl ? Uri.UnescapeDataString(path) : path).Replace('\\', '/').TrimEnd('/');
        var label = labelPath[(labelPath.LastIndexOf('/') + 1)..];
        if (label.Length == 0) label = "File";
        if (label.Any(char.IsControl)) return false;
        string? href = null;
        string? local = null;
        if (isWeb) href = path; // Lexical parity only; never open a browser from a citation.
        else if (!isNetwork && (isFileUrl || isDrive || !path.Contains(':')))
        {
            var raw = (isFileUrl ? path : path.Replace("%", "%25", StringComparison.Ordinal))
                .Replace("#", "%23", StringComparison.Ordinal).Replace("?", "%3F", StringComparison.Ordinal);
            var from = raw.Length - raw.TrimStart(' ').Length;
            var to = raw.TrimEnd(' ').Length;
            href = string.Concat(Enumerable.Repeat("%20", from)) + raw[from..to] + string.Concat(Enumerable.Repeat("%20", raw.Length - to));
            if (!isFileUrl && !isDrive && !path.StartsWith('/') && MarkdownFileLinks.Parse(href) is null) href = "./" + href;
            if (int.TryParse(line?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber) && lineNumber > 0)
                href += FormattableString.Invariant($"#L{lineNumber}");
            if (MarkdownFileLinks.Parse(href) is { Path: var candidate } && !MarkdownFileLinks.IsNetwork(candidate) &&
                candidate.IndexOf(':', candidate.Length >= 2 && candidate[1] == ':' ? 2 : 0) < 0) local = href;
        }
        citation = new(path, label, href, local, i);
        return true;

        void Space() { while (i < end && text[i] is ' ' or '\t') i++; }
    }

    public static InlineFileReference? ResolveCodexFileCitation(CodexFileCitation citation, IReadOnlyList<InlineFileReference>? files) =>
        citation.LocalDestination is { } destination ? ResolveFileReference(destination, files) : null;
}
