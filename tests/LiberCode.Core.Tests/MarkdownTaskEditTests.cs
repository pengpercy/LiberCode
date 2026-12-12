using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownTaskEditTests
{
    [Theory]
    [InlineData("- [ ] Keep the rest of this file\n", 0, true, "- [x] Keep the rest of this file\n")]
    [InlineData("- [ ] same\r\n- [ ] same\r\n", 1, true, "- [ ] same\r\n- [x] same\r\n")]
    [InlineData("任务\r  07)  [X]\t中文 [x]", 1, false, "任务\r  07)  [ ]\t中文 [x]")]
    [InlineData("---\ntitle: A\n---\n* [x] done", 3, false, "---\ntitle: A\n---\n* [ ] done")]
    public void OnlyTheRequestedMarkerChanges(string source, int row, bool done, string expected) =>
        Assert.Equal(expected, TranscriptMarkdown.SetRenderedTask(source, row, done));

    [Theory]
    [InlineData("- [ ] task", -1)]
    [InlineData("- [ ] task", 1)]
    [InlineData("- [x] task", 0)]
    [InlineData("- [ ] ", 0)]
    [InlineData("- [ ]missing space", 0)]
    [InlineData("prose - [ ] example", 0)]
    [InlineData("```md\n- [ ] code\n```", 1)]
    [InlineData("---\n- [ ] hidden\n---\n", 1)]
    public void InvalidRowsAndNonRenderedMarkersStayInert(string source, int row) =>
        Assert.Null(TranscriptMarkdown.SetRenderedTask(source, row, true));
}
