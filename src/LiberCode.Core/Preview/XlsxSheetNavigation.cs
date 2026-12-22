using System.Globalization;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public readonly record struct XlsxGridCell(int Row, int Column)
{
    public string Address
    {
        get
        {
            var column = Column;
            var name = "";
            while (column > 0)
            {
                column--;
                name = (char)('A' + column % 26) + name;
                column /= 26;
            }
            return name + Row.ToString(CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>One horizontal cached-cell selection; both endpoints are admitted visible anchors.</summary>
public readonly record struct XlsxHorizontalSelection(XlsxGridCell Anchor, XlsxGridCell Focus)
{
    public bool IsRange => Anchor != Focus;
    public string Address => IsRange ? $"{Anchor.Address}:{Focus.Address}" : Anchor.Address;
}

public sealed class XlsxSheetNavigation
{
    private readonly bool[] _hiddenRows;
    private readonly bool[] _hiddenColumns;
    private readonly Dictionary<XlsxGridCell, Merge> _merges;
    private readonly record struct Merge(XlsxGridCell First, XlsxGridCell Last);
    public int RowCount => _hiddenRows.Length - 1;
    public int ColumnCount => _hiddenColumns.Length - 1;

    private XlsxSheetNavigation(bool[] rows, bool[] columns, Dictionary<XlsxGridCell, Merge> merges) =>
        (_hiddenRows, _hiddenColumns, _merges) = (rows, columns, merges);

    public bool IsVisibleRow(int row) => row > 0 && row <= RowCount && !_hiddenRows[row];
    public bool IsVisibleColumn(int column) => column > 0 && column <= ColumnCount && !_hiddenColumns[column];

    public XlsxGridCell? Select(XlsxGridCell requested)
    {
        var row = Visible(_hiddenRows, requested.Row, 1);
        var column = Visible(_hiddenColumns, requested.Column, 1);
        return row is { } r && column is { } c ? Anchor(new(r, c)) : null;
    }

    public XlsxGridCell? Move(XlsxGridCell current, int rows, int columns)
    {
        if (!IsVisibleRow(current.Row) || !IsVisibleColumn(current.Column) ||
            Anchor(current) != current || Math.Abs((long)rows) + Math.Abs((long)columns) != 1) return null;
        var bounds = _merges.TryGetValue(current, out var merge) ? merge : new(current, current);
        var row = rows == 0 ? current.Row : rows > 0 ? bounds.Last.Row + 1 : bounds.First.Row - 1;
        var col = columns == 0 ? current.Column : columns > 0 ? bounds.Last.Column + 1 : bounds.First.Column - 1;
        if (row < 1 || row > RowCount || col < 1 || col > ColumnCount) return current;
        var nextRow = rows == 0 ? row : Visible(_hiddenRows, row, rows, allowFallback: false);
        var nextCol = columns == 0 ? col : Visible(_hiddenColumns, col, columns, allowFallback: false);
        return nextRow is { } r && nextCol is { } c ? Anchor(new(r, c)) : current;
    }

    public XlsxHorizontalSelection ExtendHorizontal(XlsxHorizontalSelection selection, int direction)
    {
        if (direction is not (-1 or 1) || selection.Anchor.Row != selection.Focus.Row ||
            Select(selection.Anchor) != selection.Anchor || Select(selection.Focus) != selection.Focus)
            return selection;
        if (Move(selection.Focus, 0, direction) is not { } focus || focus.Row != selection.Anchor.Row)
            return selection;
        var first = Math.Min(selection.Anchor.Column, focus.Column);
        var last = Math.Max(selection.Anchor.Column, focus.Column);
        // This slice never guesses a horizontal range through a merge whose
        // anchor belongs to a different row. Preserve the last valid range.
        for (var column = first; column <= last; column++)
            if (IsVisibleColumn(column) && Anchor(new(focus.Row, column)).Row != focus.Row)
                return selection;
        return new(selection.Anchor, focus);
    }

    public bool Contains(XlsxHorizontalSelection selection, XlsxGridCell cell)
    {
        var anchor = Anchor(cell);
        return IsVisibleRow(cell.Row) && IsVisibleColumn(cell.Column) && anchor.Row == selection.Anchor.Row &&
            anchor.Column >= Math.Min(selection.Anchor.Column, selection.Focus.Column) &&
            anchor.Column <= Math.Max(selection.Anchor.Column, selection.Focus.Column);
    }

    public XlsxGridCell Anchor(XlsxGridCell cell) => _merges.TryGetValue(cell, out var merge) ? merge.First : cell;

    private static int? Visible(bool[] hidden, int requested, int direction, bool allowFallback = true)
    {
        if (hidden.Length <= 1) return null;
        requested = Math.Clamp(requested, 1, hidden.Length - 1);
        for (var i = requested; i > 0 && i < hidden.Length; i += direction)
            if (!hidden[i]) return i;
        if (allowFallback)
            for (var i = requested; i > 0 && i < hidden.Length; i -= direction)
                if (!hidden[i]) return i;
        return null;
    }

    internal static XlsxSheetNavigation? Read(XElement sheet, XNamespace ns,
        IReadOnlyList<IReadOnlyList<string>> rows, CancellationToken token)
    {
        var rowCount = rows.Count;
        var colCount = rows.Select(row => row.Count).DefaultIfEmpty().Max();
        if (rowCount is < 1 or > XlsxPreviewReader.MaximumRows || colCount is < 1 or > XlsxPreviewReader.MaximumColumns)
            return null;
        var hiddenRows = new bool[rowCount + 1];
        var hiddenCols = new bool[colCount + 1];
        var assigned = new bool[colCount + 1];
        var lastRow = 0;
        foreach (var row in sheet.Element(ns + "sheetData")!.Elements(ns + "row"))
        {
            token.ThrowIfCancellationRequested();
            var number = lastRow + 1;
            if ((string?)row.Attribute("r") is { } raw && !Number(raw, 1_048_576, out number)) return null;
            if (number <= lastRow) return null;
            lastRow = number;
            if (number > rowCount) break;
            if (!Hidden(row, out var hidden)) return null;
            hiddenRows[number] = hidden;
        }
        foreach (var column in sheet.Elements(ns + "cols").Elements(ns + "col"))
        {
            token.ThrowIfCancellationRequested();
            if (!Number((string?)column.Attribute("min"), 16_384, out var first) ||
                !Number((string?)column.Attribute("max"), 16_384, out var last) ||
                last < first || !Hidden(column, out var hidden)) return null;
            for (var i = first; i <= Math.Min(last, colCount); i++)
            {
                if (assigned[i] && hiddenCols[i] != hidden) return null;
                assigned[i] = true;
                hiddenCols[i] = hidden;
            }
        }
        var merges = new Dictionary<XlsxGridCell, Merge>();
        var count = 0;
        foreach (var element in sheet.Elements(ns + "mergeCells").Elements(ns + "mergeCell"))
        {
            token.ThrowIfCancellationRequested();
            if (++count > 2048 || (string?)element.Attribute("ref") is not { Length: > 0 and <= 32 } reference)
                return null;
            var separator = reference.IndexOf(':');
            if (separator <= 0 || !TryCell(reference.AsSpan(0, separator), out var first) ||
                !TryCell(reference.AsSpan(separator + 1), out var last) || first.Row > last.Row ||
                first.Column > last.Column || first == last) return null;
            if (first.Row > rowCount || first.Column > colCount) continue;
            if (last.Row > rowCount || last.Column > colCount) return null;
            var merge = new Merge(first, last);
            var visible = false;
            for (var r = first.Row; r <= last.Row; r++)
            for (var c = first.Column; c <= last.Column; c++)
            {
                if (!merges.TryAdd(new(r, c), merge)) return null;
                visible |= !hiddenRows[r] && !hiddenCols[c];
            }
            // Do not select an invisible anchor of a partially visible merge.
            if (visible && (hiddenRows[first.Row] || hiddenCols[first.Column])) return null;
        }
        var navigation = new XlsxSheetNavigation(hiddenRows, hiddenCols, merges);
        return navigation.Select(new(1, 1)) is null ? null : navigation;

        static bool Number(string? raw, int maximum, out int value) =>
            int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0 && value <= maximum;
        static bool Hidden(XElement element, out bool hidden)
        {
            hidden = false;
            switch ((string?)element.Attribute("hidden"))
            {
                case "1": case "true": hidden = true; return true;
                case null: case "0": case "false": return true;
                default: return false;
            }
        }
        static bool TryCell(ReadOnlySpan<char> text, out XlsxGridCell cell)
        {
            cell = default;
            var index = 0;
            var col = 0;
            while (index < text.Length && text[index] is >= 'A' and <= 'Z')
            {
                col = col * 26 + text[index++] - 'A' + 1;
                if (col > 16_384) return false;
            }
            if (col <= 0 || !int.TryParse(text[index..], NumberStyles.None, CultureInfo.InvariantCulture, out var row) ||
                row is < 1 or > 1_048_576) return false;
            cell = new(row, col);
            return true;
        }
    }
}
