using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3LargeTextWorkerContentBoundaryTests
{
    [Fact] // Frozen largeText.worker.test.ts:46, native whole-buffer parse only.
    public void TsvRetainsAnInteriorBomAndFollowingQuotesAsCellText()
    {
        const string tail = "\uFEFF\"kept\"\tlast\n";
        var source = string.Concat(Enumerable.Repeat("a\tb\n", 32)) + tail;
        var report = DelimitedPreviewReader.Parse(source, '\t');

        Assert.Equal(33, report.Rows.Count);
        Assert.All(report.Rows.Take(32), row => Assert.Equal(new[] { "a", "b" }, row));
        Assert.Equal(new[] { "\uFEFF\"kept\"", "last" }, report.Rows[32]);
        Assert.False(report.Truncated);
    }

    [Fact] // Frozen :60, parser receives bounded contiguous text, not remote worker chunks.
    public void BoundedSemicolonCsvPreservesInteriorEmptyRecordsAndMultilineQuotes()
    {
        const string text =
            "\uFEFF\r\n\r\nName, full;Role\r\nDoe, Jane;Engineer\r\n\r\nPri\"nce;\"Writer\r\nand \"\"artist\"\"\"\r\n\"\"";
        var decoded = PreviewTextDecoder.Decode(Encoding.UTF8.GetBytes(text));
        var report = DelimitedPreviewReader.Parse(decoded.Text!, ',');

        Assert.Equal(';', report.Delimiter);
        Assert.Collection(report.Rows,
            row => Assert.Equal(new[] { "Name, full", "Role" }, row),
            row => Assert.Equal(new[] { "Doe, Jane", "Engineer" }, row),
            row => Assert.Equal(new[] { "" }, row),
            row => Assert.Equal(new[] { "Pri\"nce", "Writer\r\nand \"artist\"" }, row),
            row => Assert.Equal(new[] { "" }, row));
    }

    [Fact] // Frozen :90, actual native decoder -> delimited content projection.
    public void Cp949CsvProducesTheExpectedKoreanCellsAfterPreviewDecoding()
    {
        var bytes = Convert.FromHexString("B9E8C1A4B9F8C8A32CB0C7C1B62031C1B8204F500A3130323431302C37352E363634380A");
        var decoded = PreviewTextDecoder.Decode(bytes);
        var report = DelimitedPreviewReader.Parse(decoded.Text!, ',');

        Assert.Collection(report.Rows,
            row => Assert.Equal(new[] { "배정번호", "건조 1존 OP" }, row),
            row => Assert.Equal(new[] { "102410", "75.6648" }, row));
    }
}
