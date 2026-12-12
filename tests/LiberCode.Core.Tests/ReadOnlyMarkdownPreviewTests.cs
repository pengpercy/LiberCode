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
