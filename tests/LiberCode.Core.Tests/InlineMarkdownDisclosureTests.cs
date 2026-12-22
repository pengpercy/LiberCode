using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class InlineMarkdownDisclosureTests
{
    [Fact]
    public void ReadsTheFrozenCompactHistoryBodyAndPreservesOriginalOffsets()
    {
        // apps/web/src/components/chat/MessagesTimeline.browser.test.tsx:694–
        // 737 uses this exact 18,000-character compact body.
        const string prefix = "Previous 🙂\r\n\r\n";
        const string opening = "<details><summary>Reply 0</summary>";
        const string closing = "</details>";
        var body = string.Concat(Enumerable.Repeat("compact ", 2250));
        const string suffix = "\r\n\r\nAfter.";
        var source = prefix + opening + body + closing + suffix;
        var (line, fold) = Assert.Single(TranscriptMarkdown.ReadDisclosures(source));
        Assert.Equal(2, line);
        Assert.Equal(prefix.Length, fold.SourceOffset);
        Assert.Equal(prefix, source[..fold.SourceOffset]);
        Assert.Equal("Reply 0", fold.Summary);
        Assert.Equal(body, source[fold.Body]);
        Assert.Equal(prefix.Length + opening.Length + body.Length + closing.Length, fold.End);
        Assert.Equal(suffix, source[fold.End..]);
        Assert.Equal(3, fold.NextLine);
        Assert.True(TranscriptMarkdown.IsDisclosureStart(opening + body + closing));
    }

    [Fact]
    public void InlineFormNeverPromotesAttributesNestedHtmlFencesOrOtherUnsafeMarkup()
    {
        const string valid = "<details><summary>Plan</summary>Plain body</details>";
        foreach (var source in new[]
        {
            "    " + valid, "> " + valid, "Text " + valid, valid + " trailing",
            "~~~html\n" + valid + "\n~~~", "```html\n" + valid + "\n```",
            "<!--\n" + valid + "\n-->", "<details>\n<summary>Outer</summary>\n" + valid + "\n</details>",
            valid.Replace("<details>", "<details open>"), valid.Replace("<details>", "<details onclick='ignored'>"),
            valid.Replace("<summary>", "<summary id='raw'>"), valid.Replace("Plan", "<b>Plan</b>"),
            valid.Replace("Plain body", "<script>inert raw source</script>"),
            valid.Replace("Plain body", valid), valid.Replace("Plain body", "[label](https://example.invalid/)"),
            valid.Replace("Plain body", "`source`"), valid.Replace("Plain body", new string(' ', 5)),
            valid.Replace("Plan", new string('x', 201)), valid.Replace("Plain body", new string('x', 48 * 1024)),
            valid.Replace("Plain body", "a\u0001b"), valid.Replace("Plan", " "), valid.Replace("</details>", "")
        })
        {
            Assert.Empty(TranscriptMarkdown.ReadDisclosures(source));
            // An unfinished compact line is also literal; existing multiline
            // streaming support has a separate shape, rather than guessing here.
            Assert.Empty(TranscriptMarkdown.ReadDisclosures(source, streaming: true));
        }
    }

    [Fact]
    public void InlineAndExistingMultilineFoldsStayIndependentAcrossMixedLineEndings()
    {
        const string first = "<details><summary>Same</summary>First 🙂</details>";
        const string middle = "\r\n<details>\n<summary>Same</summary>\nSecond\n</details>\r";
        const string last = "<details><summary>Last</summary>Third</details>";
        var source = first + middle + last;
        foreach (var streaming in new[] { false, true })
        {
            var folds = TranscriptMarkdown.ReadDisclosures(source, streaming);
            Assert.Equal(3, folds.Count);
            Assert.Equal("First 🙂", source[folds[0].Body]);
            Assert.Equal(first.Length, folds[0].End);
            Assert.Equal(1, folds[0].NextLine);
            Assert.Equal("\nSecond\n", source[folds[1].Body]);
            Assert.Equal(5, folds[1].NextLine);
            Assert.Equal("Third", source[folds[5].Body]);
            Assert.Equal(source.Length, folds[5].End);
            Assert.Equal(6, folds[5].NextLine);
        }
    }
}
