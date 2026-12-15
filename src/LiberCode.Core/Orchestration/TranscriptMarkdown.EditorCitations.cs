using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    // T3 contracts/editor.ts: goto editors with a remote scheme. A match is
    // file metadata, never permission to dispatch a protocol or probe a path.
    public static MarkdownFilePosition? ParseEditorFileLink(string href)
    {
        if (href is not { Length: > 0 and <= 4096 }) return null;
        var colon = href.IndexOf(':');
        if (colon is < 1 or > 15 || !System.Text.Ascii.IsValid(href.AsSpan(0, colon)) ||
            href[..colon].ToLowerInvariant() is not ("cursor" or "vscode" or "vscode-insiders" or "vscodium") ||
            !href.AsSpan(colon).StartsWith("://file/", StringComparison.Ordinal)) return null;

        // Inspect the authored path before URI normalization could remove
        // dot segments, reinterpret a slash, or decode an extra path component.
        var raw = href[(colon + "://file".Length)..];
        if (raw.Contains("%2f", StringComparison.OrdinalIgnoreCase) || raw.Contains("%3a", StringComparison.OrdinalIgnoreCase))
            return null;
        var decoded = Uri.UnescapeDataString(raw);
        if (decoded.Contains("//", StringComparison.Ordinal) ||
            decoded.Any(c => char.IsControl(c) || c is '\\' or '%' or '?' or '#' or '<' or '>' or '"')) return null;
        var drive = decoded.Length >= 4 && char.IsAsciiLetter(decoded[1]) && decoded[2] == ':' && decoded[3] == '/';
        var path = drive ? decoded[1..] : decoded;
        var position = MarkdownFileLinks.SplitFilePathPosition(path);
        if (position.Format() != path || position.Path.IndexOf(':', drive ? 2 : 0) >= 0 ||
            position.Path[(drive ? 3 : 1)..].Split('/').Any(part =>
                part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || part == "…")) return null;
        return position;
    }

    public static InlineFileReference? ResolveEditorCitation(string href, IReadOnlyList<InlineFileReference>? files)
    {
        if (files is not { Count: > 0 } || ParseEditorFileLink(href) is not { } position) return null;
        var path = position.Path;
        var file = files.FirstOrDefault(item => item.FullPath == path ||
            !path.StartsWith('/') && item.FullPath is { Length: > 0 and <= 4096 } && item.FullPath.Replace('\\', '/') == path);
        if (file is null) return null;
        return file with
        {
            FileName = path[(path.LastIndexOf('/') + 1)..],
            LineRange = position.Line is { } line ? FormattableString.Invariant($"L{line}") : null,
            Column = position.Column
        };
    }
}
