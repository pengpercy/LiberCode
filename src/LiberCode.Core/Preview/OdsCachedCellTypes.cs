namespace LiberCode.Core.Preview;

/// <summary>Only explicit cached ODS cell declarations admitted by the bounded reader.
/// Unknown is deliberately not an inferred numeric or text type.</summary>
public enum OdsCachedCellKind
{
    Unknown,
    ExplicitFloat,
    ExplicitText
}

/// <summary>Immutable type metadata for the same complete ordinary cached ODS rows.
/// This metadata neither opens a source nor grants copy authority.</summary>
public sealed class OdsCachedCellTypes
{
    internal readonly record struct Row(ulong FloatColumns, ulong TextColumns);
    private readonly Row[] _rows;

    internal OdsCachedCellTypes(IEnumerable<Row> rows) => _rows = rows.ToArray();

    public OdsCachedCellKind GetKind(XlsxGridCell cell)
    {
        if (cell.Row < 1 || cell.Row > _rows.Length ||
            cell.Column < 1 || cell.Column > OdsPreviewReader.MaximumColumns)
            return OdsCachedCellKind.Unknown;
        var row = _rows[cell.Row - 1];
        var mask = 1UL << (cell.Column - 1);
        if ((row.FloatColumns & mask) != 0) return OdsCachedCellKind.ExplicitFloat;
        return (row.TextColumns & mask) != 0 ? OdsCachedCellKind.ExplicitText : OdsCachedCellKind.Unknown;
    }
}
