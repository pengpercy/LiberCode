using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Terminal;

/// <summary>Recognizes printed HTTP(S) in one terminal row. No tracking or external IO.</summary>
public sealed record TerminalPrintedWebLink(Uri Uri, int Start, int End)
{
    public TerminalLinkCell? LogicalStart { get; init; }
    public TerminalLinkCell? LogicalEnd { get; init; }

    private const int MaximumRowLength = 2048;
    private const int MaximumCandidateStarts = 32;

    public static TerminalPrintedWebLink? AtCell(TerminalRenderSnapshot screen, (int Row, int Col) cell)
    {
        if ((uint)cell.Row >= (uint)screen.Lines.Length) return null;
        if (TerminalLogicalLink.IsSoftWrapped(screen, cell.Row))
        {
            if (TerminalLogicalLink.AtCell(screen, cell) is not { Uri: { } target } wrapped) return null;
            var start = wrapped.Start.Row == cell.Row ? wrapped.Start.Column : 0;
            var end = wrapped.End.Row == cell.Row ? wrapped.End.Column + 1
                : screen.RowWraps[cell.Row].WrapsToNextAfterColumn!.Value;
            return new(target, start, end) { LogicalStart = wrapped.Start, LogicalEnd = wrapped.End };
        }
        var row = screen.Lines[cell.Row];
        if (row.Length is 0 or > MaximumRowLength || (uint)cell.Col >= (uint)row.Length) return null;
        if (Array.Exists(row, static glyph => glyph.CombiningSuffix is not null)) return null;
        var text = string.Create(row.Length, row, static (span, cells) =>
        {
            for (var i = 0; i < cells.Length; i++)
                span[i] = (cells[i].Flags & TerminalCellFlags.WideContinuation) != 0 ? '\ufffd' : cells[i].Char;
        });
        var candidateStarts = 0;
        for (var start = 0; start <= cell.Col; start++)
        {
            if (text[start] is not ('h' or 'H') || !text.AsSpan(start).StartsWith("http", StringComparison.OrdinalIgnoreCase))
                continue;
            if (++candidateStarts > MaximumCandidateStarts) return null;
            if (!ChatWebUrls.TryReadBare(text, start, out var end, out var uri, out var scannedEnd) &&
                !TryReadBold(text, start, out end, out uri, out scannedEnd)) continue;
            if (cell.Col >= end) { start = end - 1; continue; }
            var raw = text.AsSpan(start, end - start);
            // Printable ASCII and no embedded credentials. Percent-escaped
            // URL components still use the same existing browser validation.
            foreach (var character in raw)
                if (character is < '!' or > '~') return null;
            if (uri.UserInfo.Length != 0 || scannedEnd >= row.Length - 1) return null;
            // The widest physical edge may be a partial URL; no cross-row
            // repair. A token starting at the left edge after a full row
            // might likewise be a suffix, not a fresh printed address.
            if (start == 0 && (cell.Row == 0 ? screen.ScrollbackCount != 0 :
                screen.Lines[cell.Row - 1].LastOrDefault() is var last &&
                ((last.Flags & TerminalCellFlags.WideContinuation) != 0 || !char.IsWhiteSpace(last.Char))))
                return null;
            return new(uri, start, end);
        }
        return null;
    }

    private static bool TryReadBold(string text, int start, out int end, out Uri uri, out int scannedEnd)
    {
        end = scannedEnd = start;
        uri = null!;
        // A terminal has no Markdown syntax tree. Only infer a wrapper for
        // an entire whitespace-delimited token with exact symmetric **.
        if (start < 2 || text[start - 2] != '*' || text[start - 1] != '*' ||
            (start > 2 && !char.IsWhiteSpace(text[start - 3]))) return false;

        var tokenEnd = start;
        while (tokenEnd < text.Length && !char.IsWhiteSpace(text[tokenEnd])) tokenEnd++;
        if (tokenEnd - start < 3 || text[tokenEnd - 1] != '*' || text[tokenEnd - 2] != '*' ||
            text[tokenEnd - 3] == '*') return false;

        var url = text[start..(tokenEnd - 2)];
        // Validate with the usual URL grammar, without giving the wrapper
        // characters to it. Complete consumption preserves interior stars and
        // refuses a wrapper around several tokens or a partial/malformed URL.
        if (!ChatWebUrls.TryReadBare(url, 0, out var read, out var parsed) || read != url.Length) return false;
        end = tokenEnd - 2;
        scannedEnd = tokenEnd;
        uri = parsed;
        return true;
    }
}
