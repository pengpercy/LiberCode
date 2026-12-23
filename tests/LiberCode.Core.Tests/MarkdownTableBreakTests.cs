using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownTableBreakTests
{
    [Theory]
    [InlineData("<br>")]
    [InlineData("<br/>")]
    [InlineData("<BR />")]
    [InlineData("<Br >")]
    [InlineData("<br\t/>")]
    [InlineData("<br\t >")]
    [InlineData("<bR  />")]
    public void ReadsOnlyTheExactAttributeFreeBreakAtTheCurrentOffset(string tag)
    {
        const string prefix = "abc";
        var text = prefix + tag + "next";
        Assert.True(TranscriptMarkdown.TryReadTableLineBreak(text, prefix.Length, out var end));
        Assert.Equal(prefix.Length + tag.Length, end);
        Assert.Equal("next", text[end..]);
    }

    [Theory]
    [InlineData("<br class='x'>")]
    [InlineData("<BR onclick='x' />")]
    [InlineData("<bravo>")]
    [InlineData("<brr>")]
    [InlineData("<br / >")]
    [InlineData("<br//>")]
    [InlineData("<br\n>")]
    [InlineData("<br\r/>")]
    [InlineData("<br\u00a0/>")]
    [InlineData("</br>")]
    [InlineData("<br")]
    [InlineData("<br/")]
    [InlineData("<br ")]
    public void RefusesOtherSpellingWithoutConsumingSource(string tag)
    {
        Assert.False(TranscriptMarkdown.TryReadTableLineBreak(tag, 0, out var end));
        Assert.Equal(0, end);
    }

    [Fact]
    public void RejectsInvalidOffsetsAndBackslashEscapedBreaks()
    {
        foreach (var index in new[] { -1, 4, int.MaxValue })
        {
            Assert.False(TranscriptMarkdown.TryReadTableLineBreak("<br>", index, out var end));
            Assert.Equal(index, end);
        }
        Assert.False(TranscriptMarkdown.TryReadTableLineBreak(@"\<br>", 1, out var escaped));
        Assert.Equal(1, escaped);
        Assert.True(TranscriptMarkdown.TryReadTableLineBreak(@"\\<br>", 2, out var even));
        Assert.Equal(6, even);
    }

    [Fact]
    public void FrozenTableVisibleSearchProjectionKeepsCellBoundariesLiteralCodeAndInertAnchors()
    {
        const string first = "<a href='https://commit.example.com'>Commit</a>";
        const string second = "<a href='https://branch.example.com'>Branch</a>";
        const string source = "| Status | Preview URL |\n| --- | --- |\n" +
            "| Done | " + first + "<br>" + second + " |\n" +
            "| • One<br/>• Two<BR />**Three** | `<br>` |";
        Assert.Equal(new[] { "Status", "Preview URL", "Done", first + "\n" + second,
            "• One\n• Two\nThree", "<br>" }, ThreadFind.VisibleMarkdownBlocks(source));
    }

    [Fact]
    public void OrdinaryProseFencesAndOtherTableMarkupStayLiteral()
    {
        const string outside = "Outside <br> and <a title='<br>'>X</a> stay literal.";
        const string literal = "a<br class='x'>b<BR / >c</br>d\\<br>e<a title='<br>'>X</a><img alt=\"<BR />\">";
        const string source = outside + "\n\n" +
            "| Label | Note |\n| --- | --- |\n| " + literal + "<br>next | `<BR />` |";
        Assert.Equal(new[] { outside, "Label", "Note", literal + "\nnext", "<BR />" },
            ThreadFind.VisibleMarkdownBlocks(source));
        Assert.Equal("Literal <br>", ThreadFind.VisibleMarkdown("```html\nLiteral <br>\n```"));
    }
}
