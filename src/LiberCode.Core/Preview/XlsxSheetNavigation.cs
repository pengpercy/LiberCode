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

/// <summary>A bounded two-axis range. Focus may be a covered cell, unlike a collapsed anchor.</summary>
public readonly record struct XlsxGridSelection(XlsxGridCell Anchor, XlsxGridCell Focus)
{
    public bool IsRange => Anchor != Focus;
    public string Address => IsRange ? $"{Anchor.Address}:{Focus.Address}" : Anchor.Address;
}

public readonly record struct XlsxGridRectangle(int Top, int Left, int Bottom, int Right)
{
    public bool Contains(XlsxGridCell cell) =>
        cell.Row >= Top && cell.Row <= Bottom && cell.Column >= Left && cell.Column <= Right;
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

    /// <summary>Expands the admitted rectangle over every touched merge, with no repeated cell visits.</summary>
    public XlsxGridRectangle? Cover(XlsxGridSelection selection) =>
        Valid(selection) ? CoverRaw(selection.Anchor, selection.Focus) : null;

    private bool Valid(XlsxGridSelection selection) =>
        IsVisibleRow(selection.Anchor.Row) && IsVisibleColumn(selection.Anchor.Column) &&
        Anchor(selection.Anchor) == selection.Anchor &&
        IsVisibleRow(selection.Focus.Row) && IsVisibleColumn(selection.Focus.Column);

    private XlsxGridRectangle CoverRaw(XlsxGridCell anchor, XlsxGridCell focus)
    {
        var region = new XlsxGridRectangle(Math.Min(anchor.Row, focus.Row), Math.Min(anchor.Column, focus.Column),
            Math.Max(anchor.Row, focus.Row), Math.Max(anchor.Column, focus.Column));
        // Every expansion schedules only newly included, disjoint strips.
        // The already validated cached rectangle bounds this walk to 500×50 cells.
        var pending = new Stack<XlsxGridRectangle>();
        pending.Push(region);
        while (pending.TryPop(out var scan))
        {
            for (var row = scan.Top; row <= scan.Bottom; row++)
            for (var column = scan.Left; column <= scan.Right; column++)
            {
                // Invisible cells cannot cause otherwise unrelated visible cells to
                // enter a selection; a partially visible merge still expands on
                // contact with any of its admitted visible cells.
                if (!IsVisibleRow(row) || !IsVisibleColumn(column) ||
                    !_merges.TryGetValue(new(row, column), out var merge)) continue;
                var next = new XlsxGridRectangle(Math.Min(region.Top, merge.First.Row),
                    Math.Min(region.Left, merge.First.Column), Math.Max(region.Bottom, merge.Last.Row),
                    Math.Max(region.Right, merge.Last.Column));
                if (next == region) continue;
                Add(next.Top, next.Left, region.Top - 1, next.Right);
                Add(region.Bottom + 1, next.Left, next.Bottom, next.Right);
                Add(region.Top, next.Left, region.Bottom, region.Left - 1);
                Add(region.Top, region.Right + 1, region.Bottom, next.Right);
                region = next;
            }
        }
        return region;

        void Add(int top, int left, int bottom, int right)
        {
            if (top <= bottom && left <= right) pending.Push(new(top, left, bottom, right));
        }
    }

    public bool Contains(XlsxGridRectangle region, XlsxGridCell cell) =>
        IsVisibleRow(cell.Row) && IsVisibleColumn(cell.Column) && region.Contains(cell);

    /// <summary>Extends by a single axis, skipping a step swallowed by merged coverage.</summary>
    public XlsxGridSelection Extend(XlsxGridSelection selection, int rows, int columns)
    {
        if (!Valid(selection) || Math.Abs((long)rows) + Math.Abs((long)columns) != 1) return selection;
        var vertical = rows != 0;
        var direction = vertical ? rows : columns;
        var hidden = vertical ? _hiddenRows : _hiddenColumns;
        var from = vertical ? selection.Focus.Row : selection.Focus.Column;
        var origin = vertical ? selection.Anchor.Row : selection.Anchor.Column;
        var proposed = from + direction;
        if (proposed <= 0 || proposed >= hidden.Length ||
            Visible(hidden, proposed, direction, allowFallback: false) is not { } step) return selection;
        var covered = CoverRaw(selection.Anchor, selection.Focus);
        var next = At(step);
        if (CoverRaw(selection.Anchor, next) != covered) return Finish(next);

        // A normal increment with identical coverage is swallowed by a merge.
        // Grow past the whole covered edge, or shrink to the nearest endpoint
        // that actually contracts coverage. Search remains within the cached bounds.
        var growing = direction > 0 ? step > origin : step < origin;
        if (growing) return StepOutside();
        if (Anchor(next) == selection.Anchor) return new(selection.Anchor, selection.Anchor);

        if (CoverRaw(selection.Anchor, At(origin)) == covered)
        {
            var own = _merges.TryGetValue(selection.Anchor, out var merge)
                ? merge : new(selection.Anchor, selection.Anchor);
            var low = vertical ? own.First.Row : own.First.Column;
            var high = vertical ? own.Last.Row : own.Last.Column;
            return low == (vertical ? covered.Top : covered.Left) &&
                high == (vertical ? covered.Bottom : covered.Right) ? StepOutside() : Finish(next);
        }

        var near = origin;
        var far = step;
        while (Math.Abs(far - near) > 1)
        {
            var middle = (near + far) / 2;
            if (CoverRaw(selection.Anchor, At(middle)) == covered) far = middle;
            else near = middle;
        }
        return Visible(hidden, near, direction, allowFallback: false) is { } visible
            ? Finish(At(visible)) : selection;

        XlsxGridCell At(int position) => vertical
            ? new(position, selection.Focus.Column) : new(selection.Focus.Row, position);
        XlsxGridSelection Finish(XlsxGridCell focus) => Anchor(focus) == selection.Anchor
            ? new(selection.Anchor, selection.Anchor) : new(selection.Anchor, focus);
        XlsxGridSelection StepOutside()
        {
            var edge = direction > 0
                ? (vertical ? covered.Bottom : covered.Right) + 1
                : (vertical ? covered.Top : covered.Left) - 1;
            return edge > 0 && edge < hidden.Length &&
                Visible(hidden, edge, direction, allowFallback: false) is { } visible
                ? Finish(At(visible)) : selection;
        }
    }

    /// <summary>Extends to the visible edge of the cached sheet, not an unbounded workbook or a single merge step.</summary>
    public XlsxGridSelection ExtendToCachedEdge(XlsxGridSelection selection, int rows, int columns)
    {
        if (!Valid(selection) || Math.Abs((long)rows) + Math.Abs((long)columns) != 1) return selection;
        var vertical = rows != 0;
        var direction = vertical ? rows : columns;
        var hidden = vertical ? _hiddenRows : _hiddenColumns;
        // Start at the requested edge and walk inward only as far as its
        // first visible coordinate. The orthogonal focus and anchor stay raw.
        var edge = direction > 0 ? hidden.Length - 1 : 1;
        if (Visible(hidden, edge, -direction, allowFallback: false) is not { } admitted) return selection;
        var focus = vertical ? new XlsxGridCell(admitted, selection.Focus.Column)
            : new XlsxGridCell(selection.Focus.Row, admitted);
        // A jump does not apply ordinary Shift+Arrow's merge-step heuristic.
        // Cover resolves the display rectangle without replacing this endpoint.
        return new(selection.Anchor, focus);
    }

    public XlsxGridCell? CollapseMove(XlsxGridSelection selection, int rows, int columns)
    {
        if (!Valid(selection) || Math.Abs((long)rows) + Math.Abs((long)columns) != 1) return null;
        // Preserve the raw range focus's other coordinate while stepping out
        // of its merge. A collapsed result is always an admitted visible anchor.
        var current = selection.Focus;
        var bounds = _merges.TryGetValue(current, out var merge) ? merge : new(current, current);
        var row = rows == 0 ? current.Row : rows > 0 ? bounds.Last.Row + 1 : bounds.First.Row - 1;
        var col = columns == 0 ? current.Column : columns > 0 ? bounds.Last.Column + 1 : bounds.First.Column - 1;
        if (row < 1 || row > RowCount || col < 1 || col > ColumnCount) return Anchor(current);
        var nextRow = rows == 0 ? row : Visible(_hiddenRows, row, rows, allowFallback: false);
        var nextCol = columns == 0 ? col : Visible(_hiddenColumns, col, columns, allowFallback: false);
        return nextRow is { } r && nextCol is { } c ? Anchor(new(r, c)) : Anchor(current);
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

    internal static XlsxSheetNavigation? CreatePlain(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var columns = rows.Select(row => row.Count).DefaultIfEmpty().Max();
        if (rows.Count is < 1 or > XlsxPreviewReader.MaximumRows ||
            columns is < 1 or > XlsxPreviewReader.MaximumColumns) return null;
        return new(new bool[rows.Count + 1], new bool[columns + 1], []);
    }

    // ODS shares the existing cached-cell navigation only when its parser has
    // established complete rectangular coverage. Revalidate all coordinates at
    // this boundary; never admit unknown columns, overlaps or clipped merges.
    internal static XlsxSheetNavigation? CreateRectangularMerges(IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<XlsxGridRectangle> regions)
    {
        var plain = CreatePlain(rows);
        if (plain is null || regions.Count is < 1 or > 2048) return null;
        foreach (var region in regions)
        {
            if (region.Top < 1 || region.Bottom < region.Top || region.Bottom > rows.Count ||
                region.Left < 1 || region.Right < region.Left || region.Right > plain.ColumnCount ||
                region.Top == region.Bottom && region.Left == region.Right)
                return null;
            var first = new XlsxGridCell(region.Top, region.Left);
            var last = new XlsxGridCell(region.Bottom, region.Right);
            var merge = new Merge(first, last);
            for (var row = region.Top; row <= region.Bottom; row++)
            {
                // Every covered row must actually contain the complete
                // explicit rectangular extent, not merely a padded grid cell.
                if (region.Right > rows[row - 1].Count) return null;
                for (var col = region.Left; col <= region.Right; col++)
                {
                    var cell = new XlsxGridCell(row, col);
                    if (cell != first && rows[row - 1][col - 1].Length != 0 ||
                        !plain._merges.TryAdd(cell, merge)) return null;
                }
            }
        }
        return plain;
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
