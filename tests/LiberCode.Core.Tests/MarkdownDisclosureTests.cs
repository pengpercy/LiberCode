using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownDisclosureTests
{
    [Fact]
    public void SplitsTheFrozenTopLevelDisclosureAtOriginalSourceOffsets()
    {
        // apps/mobile/src/lib/markdownDetails.test.ts:7–21
        const string source = "Short answer.\n\n<details>\n<summary>Long details</summary>\n\nA long paragraph.\n\n</details>\n\nAfter.";
        var (line, fold) = Assert.Single(TranscriptMarkdown.ReadDisclosures(source));
        Assert.Equal(2, line);
        Assert.Equal(15, fold.SourceOffset);
        Assert.Equal("Short answer.\n\n", source[0..fold.SourceOffset]);
        Assert.Equal("Long details", fold.Summary);
        Assert.Equal("\n\nA long paragraph.\n\n", source[fold.Body]);
        Assert.Equal(87, fold.End);
        Assert.Equal("\n\nAfter.", source[fold.End..]);
        Assert.Equal(8, fold.NextLine);
    }

    [Fact]
    public void PreservesMixedLineEndingsAndFencedClosingText()
    {
        const string prefix = "🙂\r\n\r\n";
        const string body = "\r\n\r\n~~~text\n</details>\n~~~\rBody\r\n";
        const string suffix = "\r\nNext\r<details><summary>Second</summary>\nMore\n</details>";
        const string source = prefix + "<details>\r<summary>First</summary>" + body + "</details>" + suffix;
        var blocks = TranscriptMarkdown.ReadDisclosures(source);
        Assert.Equal(2, blocks.Count);
        var fold = blocks[2];
        Assert.Equal(prefix, source[..fold.SourceOffset]);
        Assert.Equal(body, source[fold.Body]);
        Assert.Equal(suffix, source[fold.End..]);
        Assert.Equal("Second", blocks[fold.NextLine + 1].Summary);
    }

    [Fact]
    public void RequiresStandaloneAdjacentUnadornedTagsOutsideFences()
    {
        const string valid = "<details>\n<summary>Plan</summary>\nStep\n</details>";
        foreach (var source in new[]
        {
            "    " + valid, "> " + valid, "Text " + valid, "<!--\n" + valid + "\n-->",
            "~~~html\n" + valid + "\n~~~", "```html\n" + valid + "\n```",
            valid.Replace("Step", valid), valid.Replace("Step", "<details><summary>Child</summary>\nx\n</details>"),
            valid.Replace("<details>", "<details open>"), valid.Replace("<summary>", "<summary id='raw'>"),
            valid.Replace("<summary>", "\n<summary>"), valid.Replace("Plan", "<b>Plan</b>"),
            valid.Replace("Plan", " "), valid.Replace("</details>", ""), valid + " trailing"
        })
            Assert.Empty(TranscriptMarkdown.ReadDisclosures(source));
    }

    [Fact]
    public void KeepsExistingLineLabelAndCharacterBounds()
    {
        const string prefix = "<details>\n<summary>Plan</summary>\n";
        const string suffix = "\n</details>";
        Assert.Empty(TranscriptMarkdown.ReadDisclosures(prefix + new string('x', 48 * 1024) + suffix));
        Assert.Empty(TranscriptMarkdown.ReadDisclosures(prefix + new string('\n', 383) + "x" + suffix));
        Assert.Empty(TranscriptMarkdown.ReadDisclosures(prefix.Replace("Plan", new string('x', 201)) + "x" + suffix));
        Assert.Single(TranscriptMarkdown.ReadDisclosures(prefix + new string('\n', 381) + "x" + suffix));
    }
}
