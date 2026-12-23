using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3DelimitedPreviewTests
{
    [Fact]
    public void ExcelMimeDoesNotHideCsvOrTreatXlsAsCsv()
    {
        Assert.Equal(',', DelimitedPreviewReader.DelimiterFor("report.csv", "application/vnd.ms-excel"));
        Assert.Null(DelimitedPreviewReader.DelimiterFor("report.xls", "application/vnd.ms-excel"));
    }

    [Fact]
    public void PreservesQuotedSeparatorsBlankCellsQuotesAndLineBreaks()
    {
        var report = DelimitedPreviewReader.Parse("\uFEFFname,notes,empty\r\n\"A, B\",\"say \"\"hi\"\"\nagain\",\r\n", ',');
        Rows(report, ["name", "notes", "empty"], ["A, B", "say \"hi\"\nagain", ""]);
        Assert.False(report.Truncated);
        Rows(DelimitedPreviewReader.Parse("one\ttwo\n\tthree", '\t'), ["one", "two"], ["", "three"]);
    }

    [Fact]
    public void DetectsSemicolonOnlyFromEvidenceOutsideQuotes()
    {
        Rows(DelimitedPreviewReader.Parse("Mass, kg;Count\n5;2", ','), ["Mass, kg", "Count"], ["5", "2"]);
        Rows(DelimitedPreviewReader.Parse("a;b\r\n1;2,5", ','), ["a", "b"], ["1", "2,5"]);
        Rows(DelimitedPreviewReader.Parse("name,notes\nAlice,\"a;b;c\"", ','), ["name", "notes"], ["Alice", "a;b;c"]);
        Rows(DelimitedPreviewReader.Parse("\"a, b\";notes\nAlice;\"say \"\"hi\"\"\nagain\"", ','), ["a, b", "notes"], ["Alice", "say \"hi\"\nagain"]);
        Rows(DelimitedPreviewReader.Parse("a,b;c", ','), ["a", "b;c"]);
        Rows(DelimitedPreviewReader.Parse("id,notes;more;extra\n1,plain\n2,ordinary", ','),
            ["id", "notes;more;extra"], ["1", "plain"], ["2", "ordinary"]);
        Rows(DelimitedPreviewReader.Parse("id,notes;more;extra\n1,plain;other;last\n2,ordinary;next;end", ','),
            ["id", "notes;more;extra"], ["1", "plain;other;last"], ["2", "ordinary;next;end"]);
        Rows(DelimitedPreviewReader.Parse("12\",name\n24\",a;b;c", ','), ["12\"", "name"], ["24\"", "a;b;c"]);
        Rows(DelimitedPreviewReader.Parse("a;b\tvalue", '\t'), ["a;b", "value"]);
        Rows(DelimitedPreviewReader.Parse("\uFEFF\r\n\r\nItem;Price\r\nBolt;3,5\r\n", ','), ["Item", "Price"], ["Bolt", "3,5"]);
        Rows(DelimitedPreviewReader.Parse("\n\nA\tB\n\n1\t2\n", '\t'), ["A", "B"], [""], ["1", "2"]);
    }

    [Fact]
    public void BoundsRowsColumnsAndCellLengthAndReportsPartialContent()
    {
        var record = string.Join(',', Enumerable.Repeat(new string('x', 2001), 31));
        var text = string.Join('\n', Enumerable.Repeat(record, 101));
        var table = DelimitedPreviewReader.Parse(text, ',');
        Assert.True(table.Truncated);
        Assert.Equal(100, table.Rows.Count);
        Assert.Equal(30, table.Rows[0].Count);
        Assert.Equal(2000, table.Rows[0][0].Length);
        Assert.True(DelimitedPreviewReader.Parse("a,\"unfinished", ',').Truncated);
    }

    [Fact]
    public void ReadsExplicitPagesBeyondTheOldPreviewLimits()
    {
        var text = string.Join('\n', Enumerable.Range(0, 128).Select(row =>
            string.Join(',', Enumerable.Range(0, 40).Select(col => $"{row}:{col}"))));
        var table = DelimitedPreviewReader.Parse(text, ',', maxRows: 128, maxColumns: 40, maxCellLength: 4096);
        Assert.Equal(128, table.Rows.Count);
        Assert.Equal("127:39", table.Rows[^1][^1]);
        Assert.False(table.Truncated);
        Assert.Equal(3000, DelimitedPreviewReader.Parse($"\"{new string('x', 3000)}\"", ',',
            maxRows: 1, maxColumns: 1, maxCellLength: 4096).Rows[0][0].Length);
    }

    [Fact]
    public void BrowserStatusDimensionsExcludeHeaderAndCountBothColumns()
    {
        var delimiter = DelimitedPreviewReader.DelimiterFor("two.csv", "text/csv");
        Assert.Equal(',', delimiter);
        var table = DelimitedPreviewReader.Parse("name,count\nAda,1\nGrace,2\n", ',');
        Assert.Equal(2, table.DataRowCount);
        Assert.Equal(2, table.ColumnCount);
        Assert.False(table.Truncated);
    }

    [Fact]
    public void RejectsBinaryAndMarksTruncatedSamplesWithoutEvaluatingValuesOrSplittingSurrogates()
    {
        Assert.Throws<InvalidDataException>(() => DelimitedPreviewReader.Parse("a\0,b", ','));
        var table = DelimitedPreviewReader.Parse("key,value\n=2+3,🚀suffix", ',', maxCellLength: 5, inputComplete: false);
        Assert.True(table.Truncated);
        Assert.Equal("=2+3", table.Rows[1][0]);
        Assert.Equal("🚀suf", table.Rows[1][1]);
        var shortCell = DelimitedPreviewReader.Parse("a🚀", ',', maxCellLength: 2);
        Assert.Equal("a", shortCell.Rows[0][0]);
        Assert.True(shortCell.Truncated);
        Assert.True(DelimitedPreviewReader.Parse(new string('x', DelimitedPreviewReader.MaximumInputCharacters + 3), ',').Truncated);
    }

    private static void Rows(DelimitedPreview actual, params string[][] expected)
    {
        Assert.Equal(expected.Length, actual.Rows.Count);
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual.Rows[i]);
    }

    [Fact]
    public void CompleteDelimitedGridRetainsExactParsedHeaderAndCellValuesWithoutReparsing()
    {
        var csv = DelimitedPreviewReader.Parse("Name,Detail,Count\n\"Alpha, Beta\",\"quote \"\"yes\"\"\nsecond line\",7\nGamma,ordinary,9\n", ',');
        var grid = Assert.IsType<XlsxSheetPreview>(csv.CreateReadOnlyGrid());
        Assert.Same(csv.Rows, grid.Rows);
        Assert.Equal("Name", grid.ValueAt(new(1, 1)));
        Assert.Equal("Alpha, Beta", grid.ValueAt(new(2, 1)));
        Assert.Equal("quote \"yes\"\nsecond line", grid.ValueAt(new(2, 2)));
        Assert.Equal("9", grid.ValueAt(new(3, 3)));
        Assert.NotNull(grid.Navigation);
        var tsv = DelimitedPreviewReader.Parse("Item\tDescription\nWidget\t\"embedded\ttab\"\n", '\t');
        var tabGrid = Assert.IsType<XlsxSheetPreview>(tsv.CreateReadOnlyGrid());
        Assert.Equal("embedded\ttab", tabGrid.ValueAt(new(2, 2)));
    }

    [Fact]
    public void DelimitedGridRefusesPartialAndNonRectangularInputsWithoutChangingTheirTextRows()
    {
        var partial = new[]
        {
            DelimitedPreviewReader.Parse("Name,Value\nItem,7\n", ',', inputComplete: false),
            DelimitedPreviewReader.Parse("Name,Value\n" + string.Concat(Enumerable.Repeat("Item,7\n", 100)), ','),
            DelimitedPreviewReader.Parse("Name,Value\nItem," + new string('x', 2001), ','),
            DelimitedPreviewReader.Parse("Name,Value\nItem,\"unterminated", ','),
            DelimitedPreviewReader.Parse("Name,Value\nItem,7,extra\n", ','),
            DelimitedPreviewReader.Parse("Name,Value\n", ',')
        };
        foreach (var item in partial) Assert.Null(item.CreateReadOnlyGrid());
        Assert.All(partial.Take(4), value => Assert.True(value.Truncated));
        Assert.False(partial[4].Truncated);
        Assert.Equal("extra", partial[4].Rows[1][2]);
        Assert.Throws<InvalidDataException>(() => DelimitedPreviewReader.Parse("Name,Value\nItem,\0", ','));
    }
}
