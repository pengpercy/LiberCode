using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

public sealed record XlsxSheetPreview(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated)
{
    public XlsxSheetNavigation? Navigation { get; init; }
    // Only the ODS parser can attach immutable type provenance. Ordinary
    // XLSX, CSV and other grid snapshots retain null.
    public OdsCachedCellTypes? OdsCellTypes { get; internal init; }
    public string ValueAt(XlsxGridCell cell) =>
        cell.Row > 0 && cell.Row <= Rows.Count && cell.Column > 0 && cell.Column <= Rows[cell.Row - 1].Count
            ? Rows[cell.Row - 1][cell.Column - 1] : "";
}

/// <summary>Display-only first worksheet of an already authorized, bounded XLSX snapshot.</summary>
public static class XlsxPreviewReader
{
    public const int MaximumArchiveBytes = 16 * 1024 * 1024;
    public const int MaximumRows = 500;
    public const int MaximumColumns = 50;
    public const int MaximumCellCharacters = 2048;
    private const int MaxPartBytes = 4 * 1024 * 1024;
    private const int MaxStylesBytes = 128 * 1024;
    private const int MaxSharedStrings = 50_000;
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    public sealed class SheetChoice
    {
        internal SheetChoice(string name, string part) { Name = name; Part = part; }
        public string Name { get; }
        internal string Part { get; }
        public override string ToString() => Name;
    }

    public sealed class Workbook
    {
        private readonly LocalArchivePreview _archive;
        private readonly SheetChoice _first;
        private readonly int _budget;
        private readonly bool _hasOtherSheets;
        private readonly XlsxPreviewDates? _dates;

        internal Workbook(LocalArchivePreview archive, SheetChoice first, IReadOnlyList<SheetChoice> choices,
            int budget, bool hasOtherSheets, XlsxPreviewDates? dates)
        {
            _archive = archive;
            _first = first;
            Choices = choices;
            _budget = budget;
            _hasOtherSheets = hasOtherSheets;
            _dates = dates;
        }

        public IReadOnlyList<SheetChoice> Choices { get; }

        public XlsxSheetPreview ReadFirst(CancellationToken token = default) =>
            ReadWorksheet(_archive, _first, _budget, _hasOtherSheets,
                !_hasOtherSheets || Choices.Count > 1, _dates, token);

        public XlsxSheetPreview ReadSheet(SheetChoice choice, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!Choices.Any(candidate => ReferenceEquals(candidate, choice))) throw InvalidWorkbook();
            return ReadWorksheet(_archive, choice, _budget, false, true, _dates, token);
        }
    }

    public static XlsxSheetPreview Read(byte[] snapshot, CancellationToken token = default) =>
        Open(snapshot, token).ReadFirst(token);

    public static Workbook Open(byte[] snapshot, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        token.ThrowIfCancellationRequested();
        if (snapshot.Length is < 22 or > MaximumArchiveBytes) throw InvalidWorkbook();
        // Reuse the classic ZIP verifier and exact-member CRC decoder. All
        // relationship targets are allowlisted package names, never OS paths.
        var archive = LocalArchivePreview.Open("workbook.zip", snapshot);
        var remainingBytes = 8 * 1024 * 1024;
        var workbook = ReadPart(archive, "xl/workbook.xml", Main + "workbook", ref remainingBytes, token);
        var declared = workbook.Element(Main + "sheets")?.Elements(Main + "sheet");
        if (declared is null || declared.FirstOrDefault() is not { } first) throw InvalidWorkbook();
        var relationships = ReadPart(archive, "xl/_rels/workbook.xml.rels", PackageRelationships + "Relationships",
            ref remainingBytes, token);

        var byId = new Dictionary<string, XElement?>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var duplicatePaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relation in relationships.Elements(PackageRelationships + "Relationship"))
        {
            token.ThrowIfCancellationRequested();
            if ((string?)relation.Attribute("Id") is { Length: > 0 and <= 128 } id &&
                !byId.TryAdd(id, relation)) byId[id] = null;
            if (WorksheetPart(relation) is { } part && !paths.Add(part)) duplicatePaths.Add(part);
        }
        var firstChoice = Choice(first) ?? throw InvalidWorkbook();
        List<SheetChoice> options = [];
        if (Visible(first) && !duplicatePaths.Contains(firstChoice.Part))
        {
            var declaredIds = new HashSet<string>(StringComparer.Ordinal);
            var ambiguousIds = new HashSet<string>(StringComparer.Ordinal);
            var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ambiguousLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in declared)
            {
                token.ThrowIfCancellationRequested();
                if ((string?)item.Attribute(OfficeRelationships + "id") is { Length: > 0 and <= 128 } id &&
                    !declaredIds.Add(id)) ambiguousIds.Add(id);
                if ((string?)item.Attribute("name") is { Length: > 0 and <= 128 } label &&
                    !labels.Add(label)) ambiguousLabels.Add(label);
            }
            var presentParts = archive.Entries.Where(entry => !entry.Directory && entry.Size is > 0 and <= MaxPartBytes)
                .Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
            foreach (var item in declared.Take(16))
            {
                token.ThrowIfCancellationRequested();
                if (!Visible(item) || (string?)item.Attribute(OfficeRelationships + "id") is not { } id ||
                    ambiguousIds.Contains(id) || Choice(item) is not { } option ||
                    ambiguousLabels.Contains(option.Name) || duplicatePaths.Contains(option.Part) ||
                    !presentParts.Contains(option.Part)) continue;
                options.Add(ReferenceEquals(item, first) ? firstChoice : option);
            }
            if (options.Count == 0 || !ReferenceEquals(options[0], firstChoice)) options.Clear();
        }
        var dates = ReadOptionalDates();
        return new(archive, firstChoice, options.AsReadOnly(), remainingBytes, declared.Skip(1).Any(), dates);

        XlsxPreviewDates? ReadOptionalDates()
        {
            const string stylePath = "xl/styles.xml";
            var styles = relationships.Elements(PackageRelationships + "Relationship")
                .Where(item => (string?)item.Attribute("Type") == OfficeRelationships.NamespaceName + "/styles")
                .Take(2).ToArray();
            if (styles.Length != 1 ||
                (string?)styles[0].Attribute("TargetMode") is not (null or "Internal") ||
                (string?)styles[0].Attribute("Target") is not ("styles.xml" or "/xl/styles.xml"))
                return null;

            var entry = archive.Entries.FirstOrDefault(item => item.Path == stylePath && !item.Directory);
            if (entry is null || entry.Size is <= 0 or > MaxStylesBytes) return null;
            var parts = options.Select(option => option.Part).ToHashSet(StringComparer.Ordinal);
            parts.Add(firstChoice.Part);
            var largestWorksheet = archive.Entries.Where(item => !item.Directory && parts.Contains(item.Path))
                .Select(item => item.Size).DefaultIfEmpty().Max();
            var sharedSize = archive.Entries.FirstOrDefault(item => item.Path == "xl/sharedStrings.xml" &&
                !item.Directory)?.Size ?? 0;
            // Optional display metadata must not crowd out any admitted
            // worksheet or shared string part in the existing read budget.
            if (entry.Size > remainingBytes - largestWorksheet - sharedSize) return null;
            try
            {
                return XlsxPreviewDates.Create(workbook, ReadPart(archive, stylePath, Main + "styleSheet",
                    ref remainingBytes, token));
            }
            catch (InvalidDataException) { return null; }
        }

        SheetChoice? Choice(XElement item) =>
            (string?)item.Attribute("name") is { Length: > 0 and <= 128 } name &&
            (string?)item.Attribute(OfficeRelationships + "id") is { Length: > 0 and <= 128 } id &&
            byId.TryGetValue(id, out var relation) && relation is not null &&
            WorksheetPart(relation) is { } part ? new(name, part) : null;
    }

    private static bool Visible(XElement sheet) => (string?)sheet.Attribute("state") is null or "visible";

    private static string? WorksheetPart(XElement relation)
    {
        if ((string?)relation.Attribute("Type") != OfficeRelationships.NamespaceName + "/worksheet" ||
            (string?)relation.Attribute("TargetMode") is not (null or "Internal") ||
            (string?)relation.Attribute("Target") is not { } target)
            return null;
        const string prefix = "worksheets/sheet";
        var local = target.StartsWith("/xl/", StringComparison.Ordinal) ? target[4..] : target;
        if (!local.StartsWith(prefix, StringComparison.Ordinal) || !local.EndsWith(".xml", StringComparison.Ordinal) ||
            local.Length <= prefix.Length + 4 || local.Length > prefix.Length + 14)
            return null;
        // Admit the literal worksheet spelling "sheet 1.xml" in the existing
        // package directory, not URI decoding or a general relationship path.
        // Preserve the exact member name and the original nine-digit bound.
        var digits = local.AsSpan(prefix.Length, local.Length - prefix.Length - 4);
        if (digits[0] == ' ') digits = digits[1..];
        if (digits.Length is < 1 or > 9) return null;
        foreach (var digit in digits)
            if (!char.IsAsciiDigit(digit)) return null;
        return "xl/" + local;
    }

    private static XlsxSheetPreview ReadWorksheet(LocalArchivePreview archive, SheetChoice choice, int remainingBytes,
        bool hasOtherSheets, bool allowNavigation, XlsxPreviewDates? dates, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = choice.Name;
        var sheet = ReadPart(archive, choice.Part, Main + "worksheet", ref remainingBytes, token);
        var data = sheet.Element(Main + "sheetData") ?? throw InvalidWorkbook();
        XElement[]? shared = null;
        var sharedText = new Dictionary<int, string>();
        var rows = new List<IReadOnlyList<string>>();
        var remainingCharacters = 2 * 1024 * 1024;
        var lastRow = 0;
        // Additional worksheets are a summary hint, not missing cells in this worksheet.
        var truncated = false;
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
                var type = (string?)cell.Attribute("t");
                var value = type switch
                {
                    "s" => StringAt(cached),
                    "inlineStr" => StringContent(cell.Element(Main + "is")),
                    null or "n" => dates?.FormatCachedInteger(type, (string?)cell.Attribute("s"), cached,
                        cell.Element(Main + "f") is not null) ?? cached,
                    "str" or "b" or "e" or "d" => cached,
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
        return new(name, rows.AsReadOnly(), truncated || hasOtherSheets)
        {
            // Never present a truncated prefix as a complete selectable/copyable cell.
            Navigation = truncated || !allowNavigation ? null : XlsxSheetNavigation.Read(sheet, Main, rows, token)
        };

        string StringAt(string value)
        {
            shared ??= ReadPart(archive, "xl/sharedStrings.xml", Main + "sst", ref remainingBytes, token).Elements(Main + "si")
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
    }

    private static XElement ReadPart(LocalArchivePreview archive, string path, XName root,
        ref int remainingBytes, CancellationToken token)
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
