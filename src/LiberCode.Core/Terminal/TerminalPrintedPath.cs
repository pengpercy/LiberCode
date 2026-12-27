namespace LiberCode.Core.Terminal;

/// <summary>A literal terminal path and its painted cells. Not a filesystem path or an open permission.</summary>
public sealed record TerminalPrintedPath(string Text, TerminalLinkCell Start, TerminalLinkCell End)
{
    public static TerminalPrintedPath? AtCell(TerminalRenderSnapshot screen, (int Row, int Col) cell)
    {
        if ((uint)cell.Row >= (uint)screen.Lines.Length) return null;
        var paintedRow = screen.Lines[cell.Row];
        if ((uint)cell.Col >= (uint)paintedRow.Length || paintedRow.Length is 0 or > 2048) return null;
        if (Array.Exists(paintedRow, static glyph => glyph.CombiningSuffix is not null ||
            (glyph.Flags & TerminalCellFlags.Concealed) != 0)) return null;
        var wrapped = TerminalLogicalLink.IsSoftWrapped(screen, cell.Row);
        TerminalLogicalLine? logical;
        if (wrapped)
        {
            logical = TerminalLogicalLink.Collect(screen, cell.Row);
            if (logical is null) return null; // Never restart inside a cropped logical line.
        }
        else
        {
            var text = string.Create(paintedRow.Length, paintedRow, static (chars, row) =>
            {
                for (var i = 0; i < chars.Length; i++)
                    chars[i] = row[i].AddressChar;
            }).TrimEnd(' ');
            logical = new(text, [new(cell.Row, text, 0, text.Length)]) { RawLength = paintedRow.Length };
        }

        if (logical.Text.Length is 0 or > 1024 || logical.Text.Length >= logical.RawLength) return null;
        var segment = logical.Segments.First(item => item.Row == cell.Row);
        if ((uint)cell.Col >= (uint)segment.Text.Length) return null;
        var hit = segment.StartOffset + cell.Col;
        var source = logical.Text.AsSpan();
        var start = source.Length - source.TrimStart(' ').Length;
        var last = source.Length;
        var powerShell = source[start..].StartsWith("PS ", StringComparison.Ordinal);
        if (powerShell)
        {
            if (source[^1] != '>') return null;
            start += 3;
            last--; // Do not copy the PowerShell prompt delimiter.
        }

        if (hit < start || hit >= last) return null;
        var literal = source[start..last];
        if (literal.StartsWith("~/", StringComparison.Ordinal))
        {
            if (powerShell || !ValidComponents(literal[2..], windows: false, allowSpace: false)) return null;
        }
        else
        {
            if (literal.Length < 4 || !char.IsAsciiLetter(literal[0]) || literal[1] != ':' ||
                literal[2] is not ('\\' or '/') || !ValidComponents(literal[3..], windows: true, allowSpace: powerShell))
                return null;
        }

        return new(literal.ToString(), CellAt(start), CellAt(last - 1));

        TerminalLinkCell CellAt(int offset)
        {
            var row = logical.Segments.First(part => offset < part.EndOffset);
            return new(row.Row, offset - row.StartOffset);
        }
    }

    private static bool ValidComponents(ReadOnlySpan<char> path, bool windows, bool allowSpace)
    {
        if (path.IsEmpty) return false;
        var first = 0;
        for (var i = 0; i <= path.Length; i++)
        {
            if (i == path.Length || path[i] == '/' || windows && path[i] == '\\')
            {
                var part = path[first..i];
                if (part.IsEmpty || part.SequenceEqual(".") || part.SequenceEqual("..") ||
                    part[0] == ' ' || part[^1] == ' ' || windows && part[^1] == '.') return false;
                first = i + 1;
            }
            else if (!char.IsAsciiLetterOrDigit(path[i]) &&
                path[i] is not ('_' or '-' or '.' or '@' or '+' or '(' or ')') &&
                !(allowSpace && path[i] == ' ')) return false;
        }
        return true;
    }
}
