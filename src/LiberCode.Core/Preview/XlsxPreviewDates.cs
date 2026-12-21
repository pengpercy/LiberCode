using System.Globalization;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

/// <summary>Formats built-in short dates using only validated, in-package SpreadsheetML metadata.</summary>
internal sealed class XlsxPreviewDates
{
    private const int MaximumFormats = 4096;
    private const int LastExcelSerial = 2_958_465;
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private readonly bool[] _shortDateStyles;

    private XlsxPreviewDates(bool[] shortDateStyles) => _shortDateStyles = shortDateStyles;

    internal static XlsxPreviewDates? Create(XElement workbook, XElement styles)
    {
        if (workbook.Name != Main + "workbook" || styles.Name != Main + "styleSheet") return null;
        var properties = workbook.Elements(Main + "workbookPr").Take(2).ToArray();
        // Do not guess a calendar for the alternate epoch or ambiguous metadata.
        if (properties.Length > 1 || (string?)properties.FirstOrDefault()?.Attribute("date1904") is not (null or "0" or "false"))
            return null;

        var tables = styles.Elements(Main + "cellXfs").Take(2).ToArray();
        if (tables.Length != 1) return null;
        var formats = tables[0].Elements(Main + "xf").Take(MaximumFormats + 1).ToArray();
        if (formats.Length is 0 or > MaximumFormats) return null;
        if ((string?)tables[0].Attribute("count") is { } count &&
            (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var declared) ||
             declared != formats.Length))
            return null;

        // Do not interpret an overridden built-in ID or parse arbitrary format strings.
        if (styles.Elements(Main + "numFmts").SelectMany(table => table.Elements(Main + "numFmt")).Any(format =>
            int.TryParse((string?)format.Attribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture,
                out var id) && id == 14)) return null;

        var known = formats.Select(format =>
            (string?)format.Attribute("numFmtId") == "14" &&
            (string?)format.Attribute("applyNumberFormat") is null or "1" or "true").ToArray();
        return known.Contains(true) ? new(known) : null;
    }

    internal string FormatCachedInteger(string? cellType, string? styleIndex, string cached, bool hasFormula)
    {
        if (hasFormula || cellType is not (null or "n") ||
            !int.TryParse(styleIndex, NumberStyles.None, CultureInfo.InvariantCulture, out var style) ||
            (uint)style >= (uint)_shortDateStyles.Length || !_shortDateStyles[style] ||
            !int.TryParse(cached, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) ||
            serial < 1 || serial > LastExcelSerial || serial == 60)
            return cached;

        // Excel's fictitious leap day at serial 60 shifts later dates by one.
        var date = new DateOnly(1899, 12, 31).AddDays(serial > 60 ? serial - 1 : serial);
        return date.ToString("M/d/yyyy", CultureInfo.InvariantCulture);
    }
}
