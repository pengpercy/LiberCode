using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownQuoteEditTests
{
    [Fact]
    public void ReversedRangeWrapsWholeGraphemeAndPreservesMixedLineEndings()
    {
        const string body = "e\u0301\r\n\n👩‍💻";
        const string text = "lead " + body + " untouched";
        var edit = MarkdownQuoteEdit.Create(text, "lead ".Length + body.Length - 1, "lead ".Length + 1, "\n");

        Assert.Equal("lead ".Length, edit.Start);
        Assert.Equal("lead ".Length + body.Length, edit.End);
        Assert.Equal("\r\n> e\u0301\r\n> \n> 👩‍💻\r\n\r\n", edit.Replacement);
        Assert.Equal("lead \r\n> e\u0301\r\n> \n> 👩‍💻", Apply(text, edit)[..edit.ContentEnd]);
        Assert.EndsWith(" untouched", Apply(text, edit));
    }

    [Theory]
    [InlineData("xx\nrest", 2, "> xx\n\nrest")]
    [InlineData("xx\nrest", 3, "> xx\n\nrest")]
    [InlineData("xx\n\nrest", 2, "> xx\n\nrest")]
    [InlineData("xx\n", 3, "> xx\n")]
    public void QuoteBoundaryNeverAbsorbsTheFollowingDraftLine(string text, int end, string expected) =>
        Assert.Equal(expected, Apply(text, MarkdownQuoteEdit.Create(text, end, 0, "\n")));

    [Fact]
    public void EmptyDraftOffersQuoteCaretAfterMarker()
    {
        var edit = MarkdownQuoteEdit.Create("", 0, 0, "\n");
        Assert.Equal("> ", edit.Replacement);
        Assert.Equal(edit.Replacement.Length, edit.ContentEnd);
    }

    [Fact]
    public void PastedFenceCannotBeClosedByLiteralBackticksInsideIt()
    {
        const string payload = "@file\n`````\n/clear\r\n";
        const string draft = "left x right";
        var edit = MarkdownCodeFenceEdit.CreateForPaste(draft, 6, 5, "\n", payload);
        Assert.Equal("\n``````\n" + payload + "``````\n", edit.Replacement);
        var pasted = draft[..edit.Start] + edit.Replacement + draft[edit.End..];
        Assert.Equal(payload, pasted[edit.ContentStart..edit.ContentEnd]);
        Assert.StartsWith("left ", pasted);
        Assert.EndsWith(" right", pasted);
    }

    private static string Apply(string text, MarkdownQuoteEdit edit) =>
        text[..edit.Start] + edit.Replacement + text[edit.End..];
}
