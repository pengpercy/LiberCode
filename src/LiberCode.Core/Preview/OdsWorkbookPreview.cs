using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace LiberCode.Core.Preview;

public sealed record OdsSheetPreview(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated)
{
    internal XlsxSheetPreview? OrdinaryGrid { get; init; }
}

public sealed record OdsWorkbookPreview(IReadOnlyList<OdsSheetPreview> Sheets, bool Truncated)
{
    /// <summary>Complete ordinary cached worksheets, or none when coordinates cannot be established.</summary>
    public IReadOnlyList<XlsxSheetPreview> GridSheets { get; init; } = [];
}

/// <summary>Bounded display-only ODS extraction. Accepts a complete seekable ZIP stream; never extracts files.</summary>
public static class OdsPreviewReader
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    public const int MaximumContentBytes = 4 * 1024 * 1024;
    public const int MaximumSheets = 8;
    public const int MaximumRows = 500;
    public const int MaximumColumns = 50;
    public const int MaximumCellCharacters = 2048;
    public const int MaximumSheetNameCharacters = 128;
    public const int MaximumPreviewCharacters = 2 * 1024 * 1024;
    private const int MaximumZipEntries = 4096;
    private const int MaximumXmlDepth = 64;
    private const string Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private const string Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private const string Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    public static OdsWorkbookPreview Read(Stream input, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        token.ThrowIfCancellationRequested();
        if (!input.CanRead || !input.CanSeek || input.Length is < 22 or > MaximumArchiveBytes)
            throw InvalidWorkbook();

        ValidateZipDirectory(input);
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MaximumZipEntries) throw InvalidWorkbook();
        var matches = zip.Entries.Where(entry => entry.FullName == "content.xml").Take(2).ToArray();
        if (matches.Length != 1 || matches[0].Length is <= 0 or > MaximumContentBytes)
            throw InvalidWorkbook();

        // Check actual decoded bytes, not just the untrusted ZIP length metadata.
        using var content = new MemoryStream(capacity: (int)matches[0].Length);
        using (var encoded = matches[0].Open())
        {
            var buffer = new byte[8192];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = encoded.Read(buffer);
                if (count == 0) break;
                if (content.Length + count > MaximumContentBytes) throw InvalidWorkbook();
                content.Write(buffer.AsSpan(0, count));
            }
        }
        if (content.Length != matches[0].Length) throw InvalidWorkbook();
        content.Position = 0;

        using var xml = XmlReader.Create(content, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumContentBytes,
            MaxCharactersFromEntities = 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        try { return ReadWorkbook(xml, token); }
        catch (XmlException) { throw InvalidWorkbook(); }
    }

    // Ordinary ODS files fit the classic ZIP directory format under our size cap.
    // Bound entry count before ZipArchive materializes its directory, and disallow multi-volume/ZIP64.
    private static void ValidateZipDirectory(Stream input)
    {
        const int headerSize = 22;
        var length = input.Length;
        var tail = new byte[(int)Math.Min(length, headerSize + ushort.MaxValue)];
        input.Position = length - tail.Length;
        input.ReadExactly(tail);
        Span<byte> header = stackalloc byte[46];
        for (var index = tail.Length - headerSize; index >= 0; index--)
        {
            var slice = tail.AsSpan(index);
            if (BinaryPrimitives.ReadUInt32LittleEndian(slice) != 0x06054b50 ||
                slice.Length != headerSize + BinaryPrimitives.ReadUInt16LittleEndian(slice[20..])) continue;
            var count = BinaryPrimitives.ReadUInt16LittleEndian(slice[10..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(slice[16..]);
            var bytes = BinaryPrimitives.ReadUInt32LittleEndian(slice[12..]);
            if (BinaryPrimitives.ReadUInt16LittleEndian(slice[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(slice[6..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(slice[8..]) != count ||
                count is 0 or > MaximumZipEntries || bytes < 46L * count ||
                (long)offset + bytes != length - slice.Length)
                throw InvalidWorkbook();
            // Do not let a forged low EOCD count hide thousands of actual central-directory entries.
            input.Position = offset;
            var end = (long)offset + bytes;
            for (var entry = 0; entry < count; entry++)
            {
                if (end - input.Position < header.Length) throw InvalidWorkbook();
                input.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header) != 0x02014b50 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(header[34..]) != 0)
                    throw InvalidWorkbook();
                var extra = (long)BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) +
                    BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
                if (extra > end - input.Position) throw InvalidWorkbook();
                input.Position += extra;
            }
            if (input.Position != end) throw InvalidWorkbook();
            return;
        }
        throw InvalidWorkbook();
    }

    private enum Node { Ignore, Document, Body, Workbook, Sheet, Rows, Row, Cell, Paragraph, Inline }

    private sealed class Sheet(string name)
    {
        internal readonly List<IReadOnlyList<string>> Rows = [];
        internal readonly List<OdsCachedCellTypes.Row> CellTypes = [];
        internal bool Truncated;
        internal bool PrefixExhausted;
        internal bool Ordinary = true;
        internal bool HasRepeats;
        internal readonly List<XlsxGridRectangle> RectangularMerges = [];
        // Every reserved future coordinate must be consumed by one explicit
        // empty covered cell. No row or column placeholders are inferred.
        internal readonly HashSet<XlsxGridCell> PendingCovers = [];
        internal readonly int[] PendingByRow = new int[MaximumRows + 1];
        internal OdsSheetPreview Snapshot()
        {
            var rows = Rows.AsReadOnly();
            // Mixing repeated coordinates with merged structures is deliberately
            // outside this bounded direct-cell subset; retain cached text.
            var navigation = !Ordinary || Truncated || PendingCovers.Count != 0 ? null : RectangularMerges.Count == 0
                ? XlsxSheetNavigation.CreatePlain(rows)
                : HasRepeats ? null : XlsxSheetNavigation.CreateRectangularMerges(rows, RectangularMerges);
            var grid = navigation is not null && CellTypes.Count == rows.Count
                ? new XlsxSheetPreview(name, rows, false)
                {
                    Navigation = navigation,
                    OdsCellTypes = new OdsCachedCellTypes(CellTypes)
                } : null;
            return new(name, rows, Truncated) { OrdinaryGrid = grid };
        }
    }

    private sealed class Cell(int repeat, string fallback, bool covered, OdsCachedCellKind kind)
    {
        internal readonly StringBuilder Value = new();
        internal readonly int Repeat = repeat;
        internal readonly string Fallback = fallback;
        internal readonly bool Covered = covered;
        internal readonly OdsCachedCellKind Kind = kind;
        internal bool HasParagraph;
    }

    private static OdsWorkbookPreview ReadWorkbook(XmlReader xml, CancellationToken token)
    {
        var sheets = new List<OdsSheetPreview>();
        var ancestors = new Node[MaximumXmlDepth];
        Sheet? sheet = null;
        List<string>? row = null;
        ulong floatColumns = 0, textColumns = 0;
        Cell? cell = null;
        var rowRepeat = 0;
        var characterBudget = MaximumPreviewCharacters;
        var sawWorkbook = false;
        var ordinaryWorkbook = true;
        var truncated = false;
        while (xml.Read())
        {
            token.ThrowIfCancellationRequested();
            if (xml.Depth >= MaximumXmlDepth) throw InvalidWorkbook();

            if (xml.NodeType == XmlNodeType.Element)
            {
                var parent = xml.Depth == 0 ? Node.Ignore : ancestors[xml.Depth - 1];
                var node = Identify(xml, parent);
                ancestors[xml.Depth] = node;
                // The text reader continues to display its cached values for every
                // supported document. Only complete ordinary coordinates get a grid.
                if (parent == Node.Workbook && node != Node.Sheet) ordinaryWorkbook = false;
                if (sheet is { Ordinary: true } && !OrdinaryGridElement(xml, node, parent)) sheet.Ordinary = false;

                switch (node)
                {
                    case Node.Workbook:
                        if (sawWorkbook) throw InvalidWorkbook();
                        sawWorkbook = true;
                        break;
                    case Node.Sheet:
                        if (sheets.Count >= MaximumSheets)
                        {
                            truncated = true;
                            break;
                        }
                        var name = xml.GetAttribute("name", Table);
                        var oversized = name is { Length: > MaximumSheetNameCharacters };
                        sheet = new(string.IsNullOrEmpty(name) ? $"Sheet {sheets.Count + 1}" :
                            name[..SafePrefixLength(name, MaximumSheetNameCharacters)])
                        {
                            Truncated = oversized,
                            Ordinary = OrdinaryGridElement(xml, node, parent)
                        };
                        break;
                    case Node.Row when sheet is not null:
                        if (sheet.Rows.Count == MaximumRows || sheet.PrefixExhausted)
                        {
                            sheet.Truncated = true;
                            break;
                        }
                        rowRepeat = RepeatCount(xml, "number-rows-repeated", MaximumRows);
                        sheet.HasRepeats |= rowRepeat != 1;
                        row = new(MaximumColumns);
                        floatColumns = textColumns = 0;
                        break;
                    case Node.Cell when row is not null && sheet is not null:
                        if (row.Count == MaximumColumns)
                        {
                            sheet.Truncated = true;
                            break;
                        }
                        var covered = xml.LocalName == "covered-table-cell";
                        var cellRepeat = RepeatCount(xml, "number-columns-repeated", MaximumColumns);
                        var fallback = covered ? "" : CachedValue(xml);
                        // Never infer types from displayed text. A formula or
                        // unsupported structure cannot become an ordinary grid.
                        var kind = covered || !sheet.Ordinary ? OdsCachedCellKind.Unknown : CachedCellKind(xml, fallback);
                        cell = new(cellRepeat, fallback, covered, kind);
                        sheet.HasRepeats |= cellRepeat != 1;
                        if (sheet.Ordinary)
                        {
                            var rowNumber = sheet.Rows.Count + 1;
                            var coordinate = new XlsxGridCell(rowNumber, row.Count + 1);
                            if (covered)
                            {
                                if (rowRepeat != 1 || cellRepeat != 1 || !sheet.PendingCovers.Remove(coordinate))
                                    sheet.Ordinary = false;
                                else sheet.PendingByRow[rowNumber]--;
                            }
                            else if (sheet.PendingCovers.Contains(coordinate)) sheet.Ordinary = false;
                            else
                            {
                                var columns = RepeatCount(xml, "number-columns-spanned", MaximumColumns);
                                var rows = RepeatCount(xml, "number-rows-spanned", MaximumRows);
                                if (columns > 1 || rows > 1)
                                {
                                    if (sheet.HasRepeats || rowNumber + rows - 1 > MaximumRows ||
                                        row.Count + columns > MaximumColumns || sheet.RectangularMerges.Count >= 2048)
                                        sheet.Ordinary = false;
                                    else
                                    {
                                        var region = new XlsxGridRectangle(rowNumber, coordinate.Column,
                                            rowNumber + rows - 1, row.Count + columns);
                                        // A later row may intersect a reservation from an earlier
                                        // merge. Reject the entire grid, even if its cached text is valid.
                                        for (var r = region.Top; r <= region.Bottom && sheet.Ordinary; r++)
                                        for (var c = region.Left; c <= region.Right; c++)
                                        {
                                            var position = new XlsxGridCell(r, c);
                                            if (position == coordinate) continue;
                                            if (!sheet.PendingCovers.Add(position))
                                            {
                                                sheet.Ordinary = false;
                                                break;
                                            }
                                            sheet.PendingByRow[r]++;
                                        }
                                        if (sheet.Ordinary) sheet.RectangularMerges.Add(region);
                                    }
                                }
                            }
                        }
                        break;
                    case Node.Paragraph when cell is { Covered: false }:
                        if (cell.HasParagraph) AppendText("\n");
                        cell.HasParagraph = true;
                        break;
                    case Node.Inline when cell is { Covered: false }:
                        if (xml.LocalName == "tab") AppendText("\t");
                        else if (xml.LocalName == "line-break") AppendText("\n");
                        else if (xml.LocalName == "s")
                        {
                            var spaces = RepeatCount(xml, "c", MaximumCellCharacters, Text);
                            var written = Math.Min(spaces, MaximumCellCharacters - cell.Value.Length);
                            cell.Value.Append(' ', written);
                            if (written < spaces && sheet is not null) sheet.Truncated = true;
                        }
                        break;
                }
                if (xml.IsEmptyElement) End(node);
            }
            else if (xml.NodeType == XmlNodeType.EndElement) End(ancestors[xml.Depth]);
            else if (cell is not null && xml.Depth > 0 && ancestors[xml.Depth - 1] is Node.Paragraph or Node.Inline &&
                     xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                AppendText(xml.Value);
        }
        if (!sawWorkbook) throw InvalidWorkbook();
        var isTruncated = truncated || sheets.Any(value => value.Truncated);
        return new(sheets.AsReadOnly(), isTruncated)
        {
            GridSheets = !isTruncated && ordinaryWorkbook && sheets.Count > 0 &&
                sheets.All(value => value.OrdinaryGrid is not null) &&
                sheets.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count() == sheets.Count
                    ? Array.AsReadOnly(sheets.Select(value => value.OrdinaryGrid!).ToArray()) : []
        };

        void AppendText(string text)
        {
            if (cell is null || cell.Covered) return;
            var count = SafePrefixLength(text, MaximumCellCharacters - cell.Value.Length);
            cell.Value.Append(text.AsSpan(0, count));
            if (count < text.Length && sheet is not null) sheet.Truncated = true;
        }

        void End(Node node)
        {
            if (node == Node.Cell && cell is not null && row is not null && sheet is not null)
            {
                if (!cell.HasParagraph) AppendText(cell.Fallback);
                var value = cell.Value.ToString();
                var count = Math.Min(cell.Repeat, MaximumColumns - row.Count);
                if (count < cell.Repeat) sheet.Truncated = true;
                for (var index = 0; index < count; index++)
                {
                    // MaximumColumns is 50; each bit names exactly one
                    // admitted cached coordinate, including explicit repeats.
                    var bit = 1UL << row.Count;
                    // A formatted or contradictory paragraph must not
                    // inherit numeric provenance from a different raw value.
                    if (cell.Kind == OdsCachedCellKind.ExplicitFloat && value == cell.Fallback) floatColumns |= bit;
                    else if (cell.Kind == OdsCachedCellKind.ExplicitText) textColumns |= bit;
                    row.Add(value);
                }
                cell = null;
            }
            else if (node == Node.Row && row is not null && sheet is not null)
            {
                if (sheet.PendingByRow[sheet.Rows.Count + 1] != 0) sheet.Ordinary = false;
                var count = Math.Min(rowRepeat, MaximumRows - sheet.Rows.Count);
                var cost = row.Sum(value => value.Length);
                if (cost != 0 && characterBudget / cost < count)
                {
                    count = characterBudget / cost;
                    sheet.PrefixExhausted = true;
                }
                if (count < rowRepeat) sheet.Truncated = true;
                characterBudget -= cost * count;
                var previewRow = row.AsReadOnly();
                var types = new OdsCachedCellTypes.Row(floatColumns, textColumns);
                for (var index = 0; index < count; index++)
                {
                    sheet.Rows.Add(previewRow);
                    sheet.CellTypes.Add(types);
                }
                row = null;
            }
            else if (node == Node.Sheet && sheet is not null)
            {
                sheets.Add(sheet.Snapshot());
                sheet = null;
            }
        }
    }

    // Strict coordinate-related subset. Unknown/hidden/external or
    // repeated merged data keeps the existing text preview; ordinary direct
    // row/cell repeats and explicitly covered rectangular merges are admitted
    // only with complete bounded cached coordinates.
    private static bool OrdinaryGridElement(XmlReader xml, Node node, Node parent)
    {
        bool OrdinaryAttributes(params (string Namespace, string Name)[] allowed)
        {
            if (!xml.MoveToFirstAttribute()) return true;
            var ordinary = true;
            do
            {
                if (xml.NamespaceURI == "http://www.w3.org/2000/xmlns/" ||
                    allowed.Contains((xml.NamespaceURI, xml.LocalName))) continue;
                ordinary = false;
                break;
            } while (xml.MoveToNextAttribute());
            xml.MoveToElement();
            return ordinary;
        }

        bool One(string name) => xml.GetAttribute(name, Table) is null or "1";
        bool BoundedRepeat(string name, int bound)
        {
            // The text reader's permissive fallback remains unchanged. A grid
            // needs an exact coordinate count, not a guessed or clipped repeat.
            var raw = xml.GetAttribute(name, Table);
            if (raw is null) return true;
            return raw.Length is > 0 and <= 10 && raw[0] != '0' &&
                raw.All(char.IsAsciiDigit) &&
                int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var repeat) &&
                repeat > 0 && repeat <= bound;
        }
        bool Visible() => xml.GetAttribute("visibility", Table) is null or "visible";
        return node switch
        {
            Node.Sheet => OrdinaryAttributes((Table, "name"), (Table, "visibility")) && Visible(),
            Node.Row => parent == Node.Sheet && OrdinaryAttributes((Table, "visibility"),
                (Table, "number-rows-repeated")) && Visible() && BoundedRepeat("number-rows-repeated", MaximumRows),
            Node.Cell when xml.LocalName == "covered-table-cell" => xml.IsEmptyElement && OrdinaryAttributes(),
            Node.Cell => xml.LocalName == "table-cell" && OrdinaryAttributes(
                (Table, "number-columns-repeated"), (Table, "number-columns-spanned"), (Table, "number-rows-spanned"),
                (Office, "value-type"), (Office, "value"), (Office, "boolean-value"), (Office, "date-value"),
                (Office, "time-value"), (Office, "string-value"), (Office, "currency")) &&
                BoundedRepeat("number-columns-repeated", MaximumColumns) &&
                BoundedRepeat("number-columns-spanned", MaximumColumns) && BoundedRepeat("number-rows-spanned", MaximumRows),
            Node.Paragraph => OrdinaryAttributes(),
            Node.Inline => xml.LocalName != "a" && OrdinaryAttributes((Text, "c")),
            Node.Ignore => parent == Node.Sheet && xml.NamespaceURI == Table &&
                xml.LocalName == "table-column" && OrdinaryAttributes(
                    (Table, "visibility"), (Table, "number-columns-repeated")) && Visible() &&
                One("number-columns-repeated"),
            _ => false
        };
    }

    private static Node Identify(XmlReader reader, Node parent)
    {
        var ns = reader.NamespaceURI;
        var local = reader.LocalName;
        if (reader.Depth == 0)
            return ns == Office && local == "document-content" ? Node.Document : throw InvalidWorkbook();
        if (ns == Office && parent == Node.Document && local == "body") return Node.Body;
        if (ns == Office && parent == Node.Body && local == "spreadsheet") return Node.Workbook;
        if (ns == Table && parent == Node.Workbook && local == "table") return Node.Sheet;
        if (ns == Table && parent is Node.Sheet or Node.Rows)
        {
            if (local == "table-row") return Node.Row;
            if (local is "table-rows" or "table-header-rows" or "table-row-group") return Node.Rows;
        }
        if (ns == Table && parent == Node.Row && local is "table-cell" or "covered-table-cell") return Node.Cell;
        if (ns == Text && parent == Node.Cell && local is "p" or "h") return Node.Paragraph;
        if (ns == Text && parent is Node.Paragraph or Node.Inline &&
            local is "span" or "a" or "s" or "tab" or "line-break") return Node.Inline;
        return Node.Ignore;
    }

    private static string CachedValue(XmlReader reader)
    {
        var attribute = reader.GetAttribute("value-type", Office) switch
        {
            "float" or "currency" or "percentage" => "value",
            "boolean" => "boolean-value",
            "date" => "date-value",
            "time" => "time-value",
            "string" => "string-value",
            _ => null
        };
        // table:formula and xlink:href are intentionally never read.
        return attribute is null ? "" : reader.GetAttribute(attribute, Office) ?? "";
    }

    private static OdsCachedCellKind CachedCellKind(XmlReader reader, string fallback)
    {
        // Admit only exact explicit text or a finite invariant decimal float
        // cached value. Currency, percentage, exponent, missing/malformed
        // declarations remain unknown in this limited copy metadata subset.
        return reader.GetAttribute("value-type", Office) switch
        {
            "string" => OdsCachedCellKind.ExplicitText,
            "float" when fallback.Length is > 0 and <= 64 &&
                fallback.All(character => char.IsAsciiDigit(character) || character is '+' or '-' or '.') &&
                fallback.Count(char.IsAsciiDigit) <= 28 &&
                decimal.TryParse(fallback, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out _) => OdsCachedCellKind.ExplicitFloat,
            _ => OdsCachedCellKind.Unknown
        };
    }

    private static int RepeatCount(XmlReader reader, string name, int bound, string ns = Table)
    {
        var raw = reader.GetAttribute(name, ns);
        if (string.IsNullOrEmpty(raw)) return 1;
        var total = 0;
        var capped = false;
        foreach (var ch in raw)
        {
            if (!char.IsAsciiDigit(ch)) return 1;
            if (capped) continue;
            total = total * 10 + (ch - '0');
            if (total <= bound) continue;
            total = bound + 1;
            capped = true;
        }
        return Math.Max(1, total);
    }

    private static int SafePrefixLength(string value, int maximum)
    {
        var count = Math.Min(value.Length, maximum);
        return count > 0 && count < value.Length && char.IsHighSurrogate(value[count - 1]) ? count - 1 : count;
    }

    private static InvalidDataException InvalidWorkbook() => new("Invalid or unsupported OpenDocument spreadsheet.");
}
