using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class QuotedFenceGroupTests
{
    [Fact]
    public void ClosedGroupKeepsExactLeadFenceAndNextLine()
    {
        string[] lines = ["Unrelated", "> Note:", ">", "> ```py", "> import os", ">", ">", "> def main():", "> ```", "After"];
        var group = Assert.IsType<TranscriptMarkdown.QuotedFenceGroup>(
            TranscriptMarkdown.ReadQuotedFenceGroup(lines, 1, out var pending));
        Assert.False(pending);
        Assert.Equal("Note:", group.Lead);
        Assert.Equal(3, group.FenceLine);
        Assert.Equal(9, group.NextLine);
        Assert.Equal(new TranscriptMarkdown.FencedCodeBlock("py", "import os\n\n\ndef main():", 1, true), group.Fence);
        Assert.Equal("After", lines[group.NextLine]);
    }

    [Fact]
    public void PendingTailBecomesTheSameClosedGroupWithoutLosingLiteralLines()
    {
        string[] prefix = ["> Note:", ">", "> ````py", "> import os", ">", ">", "> ```", "> def main():  "];
        Assert.Null(TranscriptMarkdown.ReadQuotedFenceGroup(prefix, 0, out var pending));
        Assert.True(pending);

        var closed = Assert.IsType<TranscriptMarkdown.QuotedFenceGroup>(
            TranscriptMarkdown.ReadQuotedFenceGroup([.. prefix, "> ````", "Next"], 0, out var afterClosing));
        Assert.False(afterClosing);
        Assert.Equal(2, closed.FenceLine);
        Assert.Equal(prefix.Length + 1, closed.NextLine);
        Assert.Equal("import os\n\n\n```\ndef main():  ", closed.Fence.Text);
        Assert.True(closed.Fence.IsClosed);
    }

    [Fact]
    public void RejectsMissingBlankNestedAlertMalformedAndShallowerWithoutPending()
    {
        string[][] ungrouped =
        [
            ["> Note:", "> ```py", "> import os", "> ```"],
            ["> Note:", ">", "> ``py", "> import os", "> ``"],
            ["> > Note:", "> >", "> > ```py", "> > import os", "> > ```"],
            ["> [!NOTE]", ">", "> ```py", "> import os", "> ```"],
            ["> Note:", ">", "> ```py", "> import os", "Unquoted", "```"],
        ];
        foreach (var lines in ungrouped)
        {
            Assert.Null(TranscriptMarkdown.ReadQuotedFenceGroup(lines, 0, out var pending));
            Assert.False(pending);
        }
    }
}
