using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MarkdownTableChatTextTests
{
    [Fact]
    public void MatchesTheFrozenPlainTextFixtureWithCjkRightAlignmentAndAnInnerFence()
    {
        string[][] rows = [["Name", "Amount"], ["Ada", "1,200"], ["東京", "5"], ["```"]];
        Assert.Equal("````\nName  Amount\n----  ------\nAda    1,200\n東京       5\n```\n````",
            MarkdownTableChatText.Serialize(rows, ["---", "---:"]));
    }

    [Fact]
    public void CentersByGraphemeWidthAndCollapsesRenderedWhitespace()
    {
        string[][] rows = [["Label", "Length"], ["e\u0301", "  one\t\r\ntwo "], ["🇯🇵", "X"]];
        Assert.Equal("```\nLabel  Length\n-----  -------\ne\u0301      one two\n🇯🇵        X\n```",
            MarkdownTableChatText.Serialize(rows, ["---", ":---:"]));
        Assert.Equal("", MarkdownTableChatText.Serialize([], []));
    }
}
