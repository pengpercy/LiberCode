using System.Text;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Terminal;

public readonly record struct TerminalLinkCell(int Row, int Column);

public readonly record struct TerminalLogicalSegment(int Row, string Text, int StartOffset, int EndOffset);

public sealed record TerminalLogicalLine(string Text, IReadOnlyList<TerminalLogicalSegment> Segments)
{
    internal int RawLength { get; init; }
}

/// <summary>Lexical printed HTTP(S) hit only. No network, file lookup, or launch authority.</summary>
public sealed record TerminalLogicalLink(string Text, Uri Uri, TerminalLinkCell Start, TerminalLinkCell End)
{
    private const int MaxRows = 8;
    private const int MaxColumns = 2048;

    public static bool IsSoftWrapped(TerminalRenderSnapshot screen, int row) =>
        screen.RowWraps.Count == screen.Lines.Length && (uint)row < (uint)screen.RowWraps.Count &&
        (screen.RowWraps[row].IsContinuation || screen.RowWraps[row].WrapsToNextAfterColumn.HasValue);

    internal static bool HasUnprojectableInkInVisibleLogicalRows(TerminalRenderSnapshot screen, int row)
    {
        static bool Decorated(TerminalCell[] cells) => Array.Exists(cells, cell => cell.CombiningSuffix is not null ||
            (cell.Flags & TerminalCellFlags.Concealed) != 0);
        if (Decorated(screen.Lines[row])) return true;
        if (!IsSoftWrapped(screen, row)) return false;
        for (var at = row; at > 0 && row - at < MaxRows && screen.RowWraps[at].IsContinuation; at--)
            if (Decorated(screen.Lines[at - 1])) return true;
        for (var at = row; at + 1 < screen.Lines.Length && at - row < MaxRows &&
            screen.RowWraps[at].WrapsToNextAfterColumn.HasValue; at++)
            if (Decorated(screen.Lines[at + 1])) return true;
        return false;
    }

    /// <summary>Returns the same complete line from either physical row; cropped chains are rejected.</summary>
    public static TerminalLogicalLine? Collect(TerminalRenderSnapshot screen, int row)
    {
        if (!IsSoftWrapped(screen, row)) return null;
        var first = row;
        var last = row;
        while (screen.RowWraps[first].IsContinuation)
        {
            if (first == 0 || row - first >= MaxRows - 1 ||
                !screen.RowWraps[first - 1].WrapsToNextAfterColumn.HasValue) return null;
            first--;
        }

        while (screen.RowWraps[last].WrapsToNextAfterColumn.HasValue)
        {
            if (last + 1 >= screen.Lines.Length || last - first >= MaxRows - 1 ||
                !screen.RowWraps[last + 1].IsContinuation) return null;
            last++;
        }

        var segments = new List<TerminalLogicalSegment>(last - first + 1);
        var builder = new StringBuilder();
        var rawLength = 0;
        for (var index = first; index <= last; index++)
        {
            var line = screen.Lines[index];
            var length = index == last ? line.Length : screen.RowWraps[index].WrapsToNextAfterColumn!.Value;
            if (length <= 0 || length > line.Length || rawLength + length > MaxColumns) return null;
            // A one-code-unit-per-column address projection cannot carry
            // decorated or concealed glyphs without disagreeing with
            // painted text. Never infer a shorter visible link from hidden bytes.
            for (var col = 0; col < length; col++)
                if (line[col].CombiningSuffix is not null ||
                    (line[col].Flags & TerminalCellFlags.Concealed) != 0) return null;
            rawLength += length;
            var text = string.Create(length, line, static (chars, cells) =>
            {
                for (var i = 0; i < chars.Length; i++)
                    chars[i] = cells[i].AddressChar;
            });
            // The final row has renderer padding; wrapped segments contain the
            // authored cells up to the provenance edge and must not trim spaces.
            if (index == last) text = text.TrimEnd(' ');
            var offset = builder.Length;
            builder.Append(text);
            segments.Add(new(index, text, offset, builder.Length));
        }
        return new(builder.ToString(), segments) { RawLength = rawLength };
    }

    public static TerminalLogicalLink? AtCell(TerminalRenderSnapshot screen, (int Row, int Col) cell)
    {
        if (Collect(screen, cell.Row) is not { } logical) return null;
        var segment = logical.Segments.First(part => part.Row == cell.Row);
        if ((uint)cell.Col >= (uint)segment.Text.Length) return null;
        var hit = segment.StartOffset + cell.Col;
        var text = logical.Text;
        var candidateStarts = 0;
        for (var start = 0; start <= hit; start++)
        {
            if (!text.AsSpan(start).StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
            if (++candidateStarts > 32) return null;
            if (!ChatWebUrls.TryReadBare(text, start, out var end, out var uri, out var scannedEnd)) continue;
            if (hit >= end) { start = end - 1; continue; }
            if (uri.UserInfo.Length != 0 || scannedEnd >= logical.RawLength - 1) return null;
            foreach (var ch in text.AsSpan(start, end - start))
                if (ch is < '!' or > '~') return null;
            foreach (var part in logical.Segments)
            {
                var edge = part.EndOffset;
                // A run of period punctuation at a physical boundary is
                // ambiguous (e.g. an authored URL followed by an ellipsis).
                // Do not make the neighboring continuation launch its prefix
                // or reinterpret the two fragments as a different destination.
                if (edge - start >= 2 && edge < scannedEnd &&
                    text.AsSpan(edge - 2, 2).SequenceEqual("..")) return null;
            }
            return new(text[start..end], uri, Cell(start), Cell(end - 1));
        }
        return null;

        TerminalLinkCell Cell(int position)
        {
            foreach (var part in logical.Segments)
                if (position < part.EndOffset) return new(part.Row, position - part.StartOffset);
            throw new InvalidOperationException("Link cell outside mapped terminal rows.");
        }
    }
}
