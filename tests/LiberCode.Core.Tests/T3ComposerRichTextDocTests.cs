using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerRichTextDocTests
{
    [Theory]
    [InlineData("`", "\n")]
    [InlineData("~", "\r\n")]
    [InlineData("`", "\r")]
    public void FencedSourceRemainsLiteralAcrossShorterFenceAndLaterProse(string marker, string eol)
    {
        var link = ComposerFileLink.Serialize("src/inside.ts");
        var outside = ComposerFileLink.Serialize("src/outside.ts");
        var literal = string.Join(eol,
            new string(marker[0], 4) + "text", "see " + link + " @b.md and $babysit now",
            new string(marker[0], 3), "still literal " + link, new string(marker[0], 4));
        var draft = literal + eol + "after " + outside + " please";
        Assert.Equal(literal + eol + "after outside.ts please", ComposerInlineTokens.FileLinksToPlainText(draft));
        var token = Assert.Single(ComposerInlineTokens.Collect(draft));
        Assert.Equal(outside, token.Source);
        Assert.Equal(outside, draft[token.Start..token.End]);
    }

    [Fact]
    public void AnUnclosedDraftFenceKeepsFollowingSourceUnmodified()
    {
        var link = ComposerFileLink.Serialize("src/inside.ts");
        var draft = "  ```text\n" + link + " @b.md and $babysit now\n";
        Assert.Equal(draft, ComposerInlineTokens.FileLinksToPlainText(draft));
        Assert.Empty(ComposerInlineTokens.Collect(draft));
    }

    [Fact]
    public void NativeSelectionWrapsInteriorClosingFenceWithoutChangingItsText()
    {
        const string source = "initial\n```\nsecret";
        var edit = MarkdownCodeFenceEdit.Create(source, source.Length, 0, "\n");
        Assert.Equal("````\ninitial\n```\nsecret\n````", edit.Replacement);
        Assert.Equal(source, edit.Replacement[edit.ContentStart..edit.ContentEnd]);
    }
}
