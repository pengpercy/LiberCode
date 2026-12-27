// Adapted from T3 Code packages/shared/src/delimitedPreview.ts at 15a3ce8.
/*
MIT License

Copyright (c) 2026 T3 Tools Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
using System.Text;

namespace LiberCode.Core.Preview;

public sealed record DelimitedPreview(IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated, char Delimiter)
{
    public int DataRowCount => Math.Max(0, Rows.Count - 1);
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows.Max(row => row.Count);

    // The native table is a projection of the existing complete bounded parse,
    // not another parser or a spreadsheet engine. Header is source row one.
    public XlsxSheetPreview? CreateReadOnlyGrid()
    {
        if (Truncated || Rows.Count is < 2 or > 100) return null;
        // The header defines the visible column extent. A complete short
        // record (including an empty record) may omit trailing fields.
        // Never synthesize source cells or admit a field beyond the header.
        var columns = Rows[0].Count;
        if (columns is < 1 or > 30 ||
            Rows.Any(row => row.Count < 1 || row.Count > columns || row.Any(cell => cell.Length > 2000)))
            return null;
        var navigation = XlsxSheetNavigation.CreatePlain(Rows);
        return navigation is null ? null : new("Delimited table", Rows, false) { Navigation = navigation };
    }
}

/// <summary>Bounded, value-only CSV/TSV preview; no formula evaluation, I/O or rendering.</summary>
public static class DelimitedPreviewReader
{
    public const int MaximumInputCharacters = 8 * 1024 * 1024;

    public static char? DelimiterFor(string name, string? mimeType = null)
    {
        var mime = mimeType?.Split(';', 2)[0].Trim().ToLowerInvariant() ?? "";
        var csv = name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
        if (mime == "text/csv" || (csv && mime == "application/vnd.ms-excel")) return ',';
        if (mime == "text/tab-separated-values") return '\t';
        if (mime is not ("" or "text/plain" or "application/octet-stream" or "binary/octet-stream" or
            "application/unknown" or "video/mp2t" or "video/vnd.dlna.mpeg-tts")) return null;
        return csv ? ',' : name.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : null;
    }

    public static DelimitedPreview Parse(ReadOnlySpan<char> text, char delimiter,
        int maxRows = 100, int maxColumns = 30, int maxCellLength = 2000,
        bool detectCsv = true, bool stripBom = true, bool inputComplete = true)
    {
        if (delimiter is not (',' or ';' or '\t')) throw new ArgumentOutOfRangeException(nameof(delimiter));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxColumns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCellLength);
        maxRows = Math.Min(maxRows, 500);
        maxColumns = Math.Min(maxColumns, 128);
        maxCellLength = Math.Min(maxCellLength, 4096);
        if (text.Length > MaximumInputCharacters)
        {
            text = text[..MaximumInputCharacters];
            if (char.IsHighSurrogate(text[^1])) text = text[..^1];
            inputComplete = false;
        }
        if (text.Contains('\0')) throw new InvalidDataException("Delimited preview contains binary data.");
        var start = stripBom && !text.IsEmpty && text[0] == '\uFEFF' ? 1 : 0;
        if (delimiter == ',' && detectCsv) delimiter = DetectCsv(text[start..], inputComplete);
        while (stripBom && start < text.Length && text[start] is '\r' or '\n') start++;
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var truncated = !inputComplete;

        void EndCell()
        {
            if (cell.Length > maxCellLength)
            {
                var limit = maxCellLength;
                if (char.IsHighSurrogate(cell[limit - 1]) && char.IsLowSurrogate(cell[limit])) limit--;
                cell.Length = limit;
                truncated = true;
            }
            if (row.Count < maxColumns) row.Add(cell.ToString());
            else truncated = true;
            cell.Clear();
        }

        for (var index = start; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch == '"')
            {
                if (quoted && index + 1 < text.Length && text[index + 1] == '"') index++;
                else if (quoted || cell.Length == 0)
                {
                    quoted = !quoted;
                    continue;
                }
            }
            if (!quoted && (ch == delimiter || ch is '\n' or '\r'))
            {
                EndCell();
                if (ch != delimiter)
                {
                    rows.Add(row);
                    row = [];
                    if (ch == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                    start = index + 1;
                    if (rows.Count == maxRows)
                        return new(rows, truncated || start < text.Length, delimiter);
                }
            }
            else if (cell.Length <= maxCellLength) cell.Append(ch);
            else truncated = true;
        }
        if (start < text.Length)
        {
            EndCell();
            rows.Add(row);
        }
        return new(rows, truncated || quoted, delimiter);
    }

    private enum Quote { Plain, Quoted, Closed }

    private static char DetectCsv(ReadOnlySpan<char> text, bool inputComplete)
    {
        var headerCommas = 0;
        var headerSemicolons = 0;
        var commas = 0;
        var semicolons = 0;
        var inHeader = true;
        var dataRecords = 0;
        var hasContent = false;
        var quote = Quote.Plain;
        var quotedRecordStart = false;
        var fieldStart = true;

        char? EndRecord()
        {
            var content = hasContent;
            var recordCommas = commas;
            var recordSemicolons = semicolons;
            hasContent = false;
            commas = 0;
            semicolons = 0;
            if (!content) return null;
            if (inHeader)
            {
                inHeader = false;
                headerCommas = recordCommas;
                headerSemicolons = recordSemicolons;
                return headerSemicolons == 0 ? ',' : null;
            }
            dataRecords++;
            if (recordSemicolons != headerSemicolons) return ',';
            if (headerCommas == 0 || recordCommas != headerCommas) return ';';
            return null;
        }

        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (quote == Quote.Quoted)
            {
                hasContent = true;
                if (ch == '"') quote = Quote.Closed;
                continue;
            }
            if (quote == Quote.Closed)
            {
                if (ch == '"')
                {
                    quote = Quote.Quoted;
                    continue;
                }
                quote = Quote.Plain;
                if (quotedRecordStart)
                {
                    quotedRecordStart = false;
                    if (ch is ',' or ';') return ch;
                }
            }
            if (ch is '\r' or '\n')
            {
                if (EndRecord() is { } result) return result;
                if (ch == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
                fieldStart = true;
                continue;
            }
            var recordStart = !hasContent;
            hasContent = true;
            if (ch == '"' && fieldStart)
            {
                quote = Quote.Quoted;
                quotedRecordStart = recordStart;
            }
            else if (ch == ',') commas++;
            else if (ch == ';') semicolons++;
            fieldStart = ch is ',' or ';';
        }
        if (inputComplete && (inHeader || hasContent) && quote != Quote.Quoted && EndRecord() is { } found)
            return found;
        if (dataRecords > 0 || inHeader) return ',';
        if (inputComplete) return headerSemicolons > headerCommas ? ';' : ',';
        return headerCommas == 0 && semicolons <= headerSemicolons ? ';' : ',';
    }
}
