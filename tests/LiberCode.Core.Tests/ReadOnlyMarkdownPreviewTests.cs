using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyMarkdownPreviewTests
{
    [Fact]
    public void VirtualSectionsRetainAllTextWithoutSplittingUtf16PairsOrCrLf()
    {
        var text = "- [ ] first\r\n\r\n" + new string('a', 4095) + "🦉" + new string('c', 4094) + "\r\n" +
            string.Concat(Enumerable.Repeat("正文\n\n", 9000)) + "final";
        var sections = ReadOnlyMarkdownPreview.Decode(Encoding.UTF8.GetBytes("\uFEFF" + text), default);
        Assert.NotNull(sections);
        Assert.Equal(text, string.Concat(sections.Select(page => page.Source)));
        Assert.False(sections[0].Literal);
        Assert.False(sections[^1].Literal);
        Assert.All(sections, section =>
        {
            Assert.InRange(section.Source.Length, 1, 4096);
            Assert.False(char.IsLowSurrogate(section.Source[0]));
            Assert.NotEqual('\r', section.Source[^1]);
        });
    }

    [Fact]
    public void CrossSectionFencesDoNotReinterpretTaskExamples()
    {
        var text = "```md\n" + string.Concat(Enumerable.Repeat("- [ ] example\n", 90)) + "```\n- [ ] real";
        var sections = ReadOnlyMarkdownPreview.Decode(Encoding.UTF8.GetBytes(text), default);
        Assert.NotNull(sections);
        Assert.Equal(text, string.Concat(sections.Select(page => page.Source)));
        Assert.All(sections.SkipLast(1), section => Assert.True(section.Literal));
        Assert.Equal(new ReadOnlyMarkdownPreview("- [ ] real", false), sections[^1]);
    }

    [Theory]
    [InlineData("> ", "> ```\r\n")]
    [InlineData("> > ", "> > ```\r\n")]
    [InlineData("> > ", "")]
    public void QuotedFenceContinuationsStayLiteralUntilCloseOrQuoteExit(string quote, string closing)
    {
        const string before = "- [ ] before\r\n\r\n";
        const string after = "- [ ] after\r\n";
        var text = before + quote + "```md\r\n" +
            string.Concat(Enumerable.Repeat(quote + "- [ ] example\r\n", 96)) + closing + after;
        var sections = ReadOnlyMarkdownPreview.Decode(Encoding.UTF8.GetBytes(text), default);
        Assert.NotNull(sections);
        Assert.Equal(text, string.Concat(sections.Select(page => page.Source)));
        Assert.Equal(new ReadOnlyMarkdownPreview(before, false), sections[0]);
        Assert.Equal(new ReadOnlyMarkdownPreview(after, false), sections[^1]);
        Assert.True(sections.Count >= 5);
        Assert.All(sections.Skip(1).SkipLast(1), section => Assert.True(section.Literal));
    }

    [Theory]
    [InlineData("\n", 14, 16, 12)]
    [InlineData("\r\n", 14, 16, 12)]
    [InlineData("\n", 3, 9, 360)]
    public void CompleteExplicitTableStartsNewBoundedSection(string newline, int proseLines, int rows, int width)
    {
        var prefix = string.Concat(Enumerable.Repeat(new string('p', width) + newline, proseLines)) + newline;
        var table = "| H | V |" + newline + "| --- | --- |" + newline +
            string.Concat(Enumerable.Range(0, rows).Select(i => $"| row{i} | {new string('a', width)} |" + newline));
        var source = prefix + table + newline + "after";
        Assert.True(table.Length < 4096);
        var sections = Decode(source);
        Assert.Equal(prefix, sections[0].Source);
        Assert.StartsWith(table, sections[1].Source);
        Assert.False(sections[1].Literal);
    }

    [Theory]
    [InlineData(31, false)] // 33 lines cannot fit.
    [InlineData(16, true)] // the native renderer also accepts non-explicit pipe rows.
    public void UnboundedOrAmbiguousTableDoesNotTriggerBoundaryShift(int rows, bool ambiguous)
    {
        var prefix = string.Concat(Enumerable.Repeat("prose\n", 14)) + "\n";
        var table = "| H | V |\n| --- | --- |\n" +
            string.Concat(Enumerable.Repeat("| a | b |\n", rows)) +
            (ambiguous ? "a | b\n" : "");
        var sections = Decode(prefix + table + "\nafter");
        Assert.StartsWith(prefix + "| H | V |", sections[0].Source);
    }

    [Fact]
    public void ByteOversizedTableKeepsBoundedFallback()
    {
        var prefix = "before\n\n";
        var table = "| H | V |\n| --- | --- |\n" +
            string.Concat(Enumerable.Repeat("| a | " + new string('x', 900) + " |\n", 5));
        Assert.StartsWith(prefix + "| H | V |", Decode(prefix + table)[0].Source);
    }

    [Fact]
    public void TableLookingFenceRowsStayLiteralAndUnrelatedFenceRetainsExistingSplit()
    {
        var prefix = "before\n\n";
        var body = string.Concat(Enumerable.Repeat("prose\n", 14)) + "\n" +
            "| H | V |\n| --- | --- |\n" + string.Concat(Enumerable.Repeat("| a | b |\n", 16));
        var sections = Decode(prefix + "```md\n" + body + "```\n" + "after");
        Assert.Equal(prefix, sections[0].Source);
        Assert.All(sections.Skip(1).SkipLast(1), section => Assert.True(section.Literal));
        Assert.Equal("after", sections[^1].Source);
    }

    [Theory]
    [InlineData("<details>\n<summary>Open</summary>\n")]
    [InlineData("$$\n")]
    [InlineData("---\n")]
    [InlineData("    indented code\n")]
    [InlineData("1. ordered list\n")]
    public void PotentialContainingBlockDoesNotCreateNewParserBoundary(string opener)
    {
        var prefix = opener + string.Concat(Enumerable.Repeat("prose\n", 11)) + "\n";
        var table = "| H | V |\n| --- | --- |\n" + string.Concat(Enumerable.Repeat("| a | b |\n", 20));
        Assert.StartsWith(prefix + "| H | V |", Decode(prefix + table)[0].Source);
    }

    [Theory]
    [InlineData(" ", " ")]
    [InlineData("", "    ")]
    public void IndentedTableOrContinuationKeepsFallback(string headerIndent, string rowIndent)
    {
        var prefix = string.Concat(Enumerable.Repeat("prose\r\n", 14)) + "\r\n";
        var table = headerIndent + "| H | V |\r\n" + headerIndent + "| --- | --- |\r\n" +
            string.Concat(Enumerable.Repeat(rowIndent + "| a | b |\r\n", 16));
        Assert.StartsWith(prefix + headerIndent + "| H | V |", Decode(prefix + table)[0].Source);
    }

    private static IReadOnlyList<ReadOnlyMarkdownPreview> Decode(string source)
    {
        var sections = ReadOnlyMarkdownPreview.Decode(Encoding.UTF8.GetBytes(source), default);
        Assert.NotNull(sections);
        Assert.Equal(source, string.Concat(sections.Select(section => section.Source)));
        Assert.All(sections, section =>
        {
            Assert.InRange(section.Source.Length, 1, 4096);
            Assert.InRange(section.Source.Count(c => c == '\n'), 0, 32);
        });
        return sections;
    }

    [Fact]
    public void InvalidTailBinaryOverflowAndCancellationNeverReturnPartialPages()
    {
        var bytes = new byte[ReadOnlyMarkdownPreview.MaximumBytes + 1];
        Array.Fill(bytes, (byte)'a');
        Assert.Null(ReadOnlyMarkdownPreview.Decode(bytes, default));
        Assert.NotNull(ReadOnlyMarkdownPreview.Decode(bytes.AsSpan(1), default));
        bytes[^1] = 0xff;
        Assert.Null(ReadOnlyMarkdownPreview.Decode(bytes.AsSpan(1), default));
        bytes[^1] = 0;
        Assert.Null(ReadOnlyMarkdownPreview.Decode(bytes.AsSpan(1), default));
        Assert.Throws<OperationCanceledException>(() => ReadOnlyMarkdownPreview.Decode(bytes, new CancellationToken(true)));
    }
}
