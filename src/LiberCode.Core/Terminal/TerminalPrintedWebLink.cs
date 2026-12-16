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
            if (!ChatWebUrls.TryReadBare(text, start, out var end, out var uri, out var scannedEnd)) continue;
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
}
