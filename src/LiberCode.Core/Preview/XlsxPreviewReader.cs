using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public sealed record XlsxSheetPreview(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated);

/// <summary>Display-only first worksheet of an already authorized, bounded XLSX snapshot.</summary>
public static class XlsxPreviewReader
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    public const int MaximumRows = 500;
    public const int MaximumColumns = 50;
    public const int MaximumCellCharacters = 2048;
    private const int MaxPartBytes = 4 * 1024 * 1024;
    private const int MaxSharedStrings = 50_000;
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static XlsxSheetPreview Read(byte[] snapshot, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        token.ThrowIfCancellationRequested();
        if (snapshot.Length is < 22 or > MaximumArchiveBytes) throw InvalidWorkbook();
        // Reuse the classic ZIP verifier and exact-member CRC decoder. All
        // relationship targets are allowlisted package names, never OS paths.
        var archive = LocalArchivePreview.Open("workbook.zip", snapshot);
        var remainingBytes = 8 * 1024 * 1024;
        var truncated = false;
        var workbook = ReadPart("xl/workbook.xml", Main + "workbook");
        var sheets = workbook.Element(Main + "sheets")?.Elements(Main + "sheet").Take(2).ToArray();
        if (sheets is not { Length: > 0 } || (string?)sheets[0].Attribute("name") is not { Length: > 0 and <= 128 } name ||
            (string?)sheets[0].Attribute(OfficeRelationships + "id") is not { Length: > 0 and <= 128 } sheetId)
            throw InvalidWorkbook();
        truncated = sheets.Length > 1;

        var relationships = ReadPart("xl/_rels/workbook.xml.rels", PackageRelationships + "Relationships");
        var relation = relationships.Elements(PackageRelationships + "Relationship")
            .Where(item => (string?)item.Attribute("Id") == sheetId).Take(2).ToArray();
        if (relation.Length != 1 ||
            (string?)relation[0].Attribute("Type") != OfficeRelationships.NamespaceName + "/worksheet" ||
            (string?)relation[0].Attribute("TargetMode") is not (null or "Internal") ||
            (string?)relation[0].Attribute("Target") is not { } target)
            throw InvalidWorkbook();
        const string prefix = "worksheets/sheet";
        var local = target.StartsWith("/xl/", StringComparison.Ordinal) ? target[4..] : target;
        if (!local.StartsWith(prefix, StringComparison.Ordinal) || !local.EndsWith(".xml", StringComparison.Ordinal) ||
            local.Length <= prefix.Length + 4 || local.Length > prefix.Length + 13)
            throw InvalidWorkbook();
        foreach (var digit in local.AsSpan(prefix.Length, local.Length - prefix.Length - 4))
            if (!char.IsAsciiDigit(digit)) throw InvalidWorkbook();

        var sheet = ReadPart("xl/" + local, Main + "worksheet");
        var data = sheet.Element(Main + "sheetData") ?? throw InvalidWorkbook();
        XElement[]? shared = null;
        var sharedText = new Dictionary<int, string>();
        var rows = new List<IReadOnlyList<string>>();
        var remainingCharacters = 2 * 1024 * 1024;
        var lastRow = 0;
        foreach (var row in data.Elements(Main + "row"))
        {
            token.ThrowIfCancellationRequested();
            var rowNumber = rows.Count + 1;
            if ((string?)row.Attribute("r") is { } rowRef &&
                (!int.TryParse(rowRef, NumberStyles.None, CultureInfo.InvariantCulture, out rowNumber) ||
                 rowNumber <= lastRow || rowNumber > 1_048_576))
                throw InvalidWorkbook();
            if (rowNumber > MaximumRows || rows.Count >= MaximumRows) { truncated = true; break; }
            while (rows.Count < rowNumber - 1) rows.Add(Array.Empty<string>());
            var values = new List<string>();
            foreach (var cell in row.Elements(Main + "c"))
            {
                token.ThrowIfCancellationRequested();
                var column = values.Count + 1;
                if ((string?)cell.Attribute("r") is { } reference)
                {
                    if (!TryColumn(reference, rowNumber, out column) || column <= values.Count)
                        throw InvalidWorkbook();
                }
                if (column > MaximumColumns) { truncated = true; break; }
                while (values.Count < column - 1) values.Add("");
                var cached = cell.Element(Main + "v")?.Value ?? "";
                var value = (string?)cell.Attribute("t") switch
                {
                    "s" => StringAt(cached),
                    "inlineStr" => StringContent(cell.Element(Main + "is")),
                    null or "n" or "str" or "b" or "e" or "d" => cached,
                    _ => ""
                };
                var length = Math.Min(value.Length, MaximumCellCharacters);
                if (length < value.Length)
                {
                    truncated = true;
                    if (char.IsHighSurrogate(value[length - 1])) length--;
                }
                if (length > remainingCharacters)
                    return new(name, rows.AsReadOnly(), true);
                remainingCharacters -= length;
                values.Add(value[..length]);
            }
            rows.Add(values.AsReadOnly());
            lastRow = rowNumber;
        }
        return new(name, rows.AsReadOnly(), truncated);

        string StringAt(string value)
        {
            shared ??= ReadPart("xl/sharedStrings.xml", Main + "sst").Elements(Main + "si")
                .Take(MaxSharedStrings + 1).ToArray();
            if (shared.Length > MaxSharedStrings ||
                !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index < 0 || index >= shared.Length)
                throw InvalidWorkbook();
            if (!sharedText.TryGetValue(index, out var text))
            {
                // Cap before caching so a repeatedly referenced large string
                // does not allocate or rescan its full contents for each cell.
                text = StringContent(shared[index]);
                if (text.Length > MaximumCellCharacters)
                {
                    var length = char.IsHighSurrogate(text[MaximumCellCharacters - 1])
                        ? MaximumCellCharacters - 1 : MaximumCellCharacters;
                    text = text[..length];
                    truncated = true;
                }
                sharedText.Add(index, text);
            }
            return text;
        }

        XElement ReadPart(string path, XName root)
        {
            var entry = archive.Entries.FirstOrDefault(item => item.Path == path && !item.Directory);
            if (entry is null || entry.Size <= 0 || entry.Size > Math.Min(MaxPartBytes, remainingBytes) ||
                archive.ReadEntry(path, out var bytes, token) != LocalArchiveEntryResult.Available ||
                !System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out var segment) ||
                segment.Array is not { } buffer)
                throw InvalidWorkbook();
            remainingBytes -= bytes.Length;
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxPartBytes, MaxCharactersFromEntities = 1024,
                IgnoreComments = true, IgnoreProcessingInstructions = true
            };
            try
            {
                using var stream = new MemoryStream(buffer, segment.Offset, segment.Count, writable: false);
                // Validate a small depth before materializing the bounded XML.
                using (var scan = XmlReader.Create(stream, settings))
                    while (scan.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (scan.Depth >= 32) throw InvalidWorkbook();
                    }
                stream.Position = 0;
                using var reader = XmlReader.Create(stream, settings);
                var xml = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
                return xml.Root is { } element && element.Name == root ? element : throw InvalidWorkbook();
            }
            catch (XmlException) { throw InvalidWorkbook(); }
        }
    }

    private static string StringContent(XElement? cell) => cell is null ? "" :
        string.Concat(cell.Elements().Select(item => item.Name == Main + "t" ? item.Value :
            item.Name == Main + "r" ? item.Element(Main + "t")?.Value : null));

    private static bool TryColumn(string reference, int row, out int column)
    {
        column = 0;
        if (reference.Length is < 2 or > 10) return false;
        var i = 0;
        while (i < reference.Length && reference[i] is >= 'A' and <= 'Z')
        {
            if (i == 3) return false;
            column = column * 26 + reference[i++] - 'A' + 1;
        }
        return column is > 0 and <= 16_384 &&
            int.TryParse(reference.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var actual) &&
            actual == row;
    }

    private static InvalidDataException InvalidWorkbook() => new("Invalid or unsupported Excel workbook.");
}
