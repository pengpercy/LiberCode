using System.Text;

namespace LiberCode.Core.Terminal;

public sealed partial class VtScreenBuffer
{
    private const int MaximumRetainedSelectionCells = 4 * 1024 * 1024;
    private const int MaximumRetainedSelectionText = 1024 * 1024;
    private long _retainedSelectionVersion;

    public sealed class RetainedSelection
    {
        internal RetainedSelection(VtScreenBuffer owner, long version, string text, int lastRow, int lastColumn)
        {
            Owner = owner;
            Version = version;
            Text = text;
            LastRow = lastRow;
            LastColumn = lastColumn;
        }

        internal VtScreenBuffer Owner { get; }
        public long Version { get; }
        public string Text { get; }
        public int LastRow { get; }
        public int LastColumn { get; }
    }

    public bool IsCurrentRetainedSelection(RetainedSelection selection)
    {
        lock (_sync)
            return ReferenceEquals(selection.Owner, this) && selection.Version == _retainedSelectionVersion;
    }

    // Whole retained primary history, or just the active alternate screen.
    // Return no selection on the text/cell cap rather than copying a truncated "all".
    public RetainedSelection? CaptureRetainedSelection()
    {
        lock (_sync)
        {
            var history = _inAltScreen ? 0 : _scrollback.Count;
            var logicalRows = history + _rows;
            var visited = 0;
            var hardBreaks = 0;
            var spaces = 0;
            var lastRow = 0;
            var lastColumn = 0;
            var text = new StringBuilder();
            for (var i = 0; i < logicalRows; i++)
            {
                var row = Row(i);
                var next = i + 1 < logicalRows ? Row(i + 1) : null;
                var wrapLimit = row.Length == _cols && next is { Length: var nextLength } && nextLength == _cols &&
                    _softWraps.TryGetValue(next, out var edge) && edge.Previous.TryGetTarget(out var previous) &&
                    ReferenceEquals(row, previous) ? Math.Clamp(edge.EndColumn, 0, row.Length) : (int?)null;
                var limit = wrapLimit ?? row.Length;
                if (limit > MaximumRetainedSelectionCells - visited) return null;
                visited += limit;
                for (var col = 0; col < limit; col++)
                {
                    var cell = row[col];
                    if ((cell.Flags & TerminalCellFlags.WideContinuation) != 0) continue;
                    if ((cell.Char is ' ' or '\0') && cell.CombiningSuffix is null or { Length: 0 })
                    {
                        spaces++;
                        continue;
                    }

                    var suffix = cell.CombiningSuffix ?? string.Empty;
                    if ((long)text.Length + hardBreaks + spaces + 1 + suffix.Length > MaximumRetainedSelectionText) return null;
                    text.Append('\n', hardBreaks).Append(' ', spaces).Append(cell.Char == '\0' ? ' ' : cell.Char).Append(suffix);
                    hardBreaks = spaces = 0;
                    lastRow = i;
                    lastColumn = col + (col + 1 < limit && (row[col + 1].Flags & TerminalCellFlags.WideContinuation) != 0 ? 1 : 0);
                }

                if (wrapLimit.HasValue) continue;
                // Preserve interior hard breaks, but strip default terminal padding
                // from each logical line after accounting for any soft wraps.
                spaces = 0;
                hardBreaks++;
            }
            return text.Length == 0 ? null : new(this, _retainedSelectionVersion, text.ToString(), lastRow, lastColumn);

            TerminalCell[] Row(int index) => index < history ? _scrollback[index] : _screen[index - history];
        }
    }
}
