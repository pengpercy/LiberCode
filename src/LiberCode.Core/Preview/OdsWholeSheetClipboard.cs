using System.Buffers;
using System.Globalization;
using System.Text;

namespace LiberCode.Core.Preview;

/// <summary>Formats one complete bounded ordinary cached ODS worksheet.
/// It is a pure serializer, not a reader, evaluator or clipboard authority.
/// Only the narrow proven signed-number/text grammar is admitted.</summary>
public static class OdsWholeSheetClipboard
{
    public static string? TryFormat(XlsxSheetPreview sheet)
    {
        const int maximumCells = 1000;
        const int maximumBytes = 64 * 1024;
        if (sheet is not { Truncated: false, Navigation: { } navigation, OdsCellTypes: { } types } ||
            navigation.RowCount < 1 || navigation.ColumnCount < 1 ||
            (long)navigation.RowCount * navigation.ColumnCount is < 2 or > maximumCells)
            return null;
        var whole = new XlsxGridSelection(new(1, 1), new(navigation.RowCount, navigation.ColumnCount));
        var raw = new XlsxGridRectangle(1, 1, navigation.RowCount, navigation.ColumnCount);
        if (navigation.Cover(whole) != raw) return null;

        var text = new StringBuilder();
        var bytes = 0;
        for (var row = 1; row <= raw.Bottom; row++)
        {
            if (!navigation.IsVisibleRow(row) || row != 1 && !AppendSeparator('\n')) return null;
            for (var column = 1; column <= raw.Right; column++)
            {
                var cell = new XlsxGridCell(row, column);
                if (!navigation.IsVisibleColumn(column) || navigation.Anchor(cell) != cell ||
                    column != 1 && !AppendSeparator('\t')) return null;
                var value = sheet.ValueAt(cell);
                if (!TryEscapeSigned(value, types.GetKind(cell), out var prefixApostrophe)) return null;
                if (prefixApostrophe && !AppendSeparator('\'')) return null;
                var remaining = value.AsSpan();
                while (!remaining.IsEmpty)
                {
                    if (Rune.DecodeFromUtf16(remaining, out var rune, out var consumed) != OperationStatus.Done ||
                        rune == Rune.ReplacementChar ||
                        Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ||
                        (bytes += rune.Utf8SequenceLength) > maximumBytes) return null;
                    remaining = remaining[consumed..];
                }
                text.Append(value);
            }
        }
        return text.ToString();

        bool AppendSeparator(char separator)
        {
            if (++bytes > maximumBytes) return false;
            text.Append(separator);
            return true;
        }
    }

    private static bool TryEscapeSigned(string value, OdsCachedCellKind kind, out bool prefixApostrophe)
    {
        prefixApostrophe = false;
        // No unknown quoted-field TSV grammar or spreadsheet coercion:
        // refuse quotes and all ambiguous formula-leading characters. Tabs,
        // newlines, controls and formatting runes are also refused by TryFormat.
        if (value.Contains('"')) return false;
        var leading = value.AsSpan().TrimStart();
        if (leading.IsEmpty) return true;
        if (Rune.DecodeFromUtf16(leading, out var firstRune, out _) != OperationStatus.Done) return false;
        var first = leading[0];
        if (first is '=' or '@' or '\'') return false;
        if (first is not ('+' or '-'))
        {
            // An unknown spreadsheet consumer may normalize compatibility
            // punctuation before interpreting a cell. Do not admit visually
            // equivalent signs, leading math symbols or combining marks.
            var normalized = firstRune.ToString().Normalize(NormalizationForm.FormKC).AsSpan().TrimStart();
            return !normalized.IsEmpty && normalized[0] is not ('=' or '+' or '-' or '@' or '\'' or '"') &&
                Rune.GetUnicodeCategory(firstRune) is not (UnicodeCategory.MathSymbol or
                    UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);
        }
        if (leading.Length != value.Length || !IsSignedDecimal(value)) return false;
        if (kind == OdsCachedCellKind.ExplicitFloat) return true;
        if (kind != OdsCachedCellKind.ExplicitText) return false;
        // The frozen ODS scenario demonstrates this exact apostrophe escape
        // for a signed numeric-looking string; it remains literal text.
        prefixApostrophe = true;
        return true;
    }

    private static bool IsSignedDecimal(string value)
    {
        if (value.Length is < 2 or > 64 || value[0] is not ('+' or '-')) return false;
        var index = 1;
        while (index < value.Length && char.IsAsciiDigit(value[index])) index++;
        if (index == 1) return false;
        if (index == value.Length) return true;
        if (value[index++] != '.') return false;
        var start = index;
        while (index < value.Length && char.IsAsciiDigit(value[index])) index++;
        return index > start && index == value.Length;
    }
}
