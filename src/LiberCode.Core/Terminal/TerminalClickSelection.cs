namespace LiberCode.Core.Terminal;

/// <summary>Computes an explicit local selection from a rendered row and a platform click count.</summary>
public static class TerminalClickSelection
{
    public static (int Start, int End)? Resolve(ReadOnlySpan<TerminalCell> row, int column, int clickCount)
    {
        if (clickCount is not (2 or 3) || (uint)column >= (uint)row.Length)
            return null;
        if (clickCount == 3)
            return (0, row.Length - 1);

        var start = column;
        while (start > 0 && IsContinuation(row[start])) --start;
        var end = column;
        var character = row[start].Char;
        if (IsWord(character))
        {
            while (start > 0)
            {
                var previous = start - 1;
                while (previous > 0 && IsContinuation(row[previous])) --previous;
                if (!IsWord(row[previous].Char)) break;
                start = previous;
            }
            while (end + 1 < row.Length && (IsWord(row[end + 1].Char) || IsContinuation(row[end + 1]))) ++end;
        }
        else
        {
            while (end + 1 < row.Length && IsContinuation(row[end + 1])) ++end;
        }
        return (start, end);
    }

    private static bool IsContinuation(TerminalCell cell) =>
        (cell.Flags & TerminalCellFlags.WideContinuation) != 0;

    private static bool IsWord(char character) => char.IsLetterOrDigit(character) || character == '_';
}
