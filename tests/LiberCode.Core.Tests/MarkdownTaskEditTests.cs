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
    [InlineData("- [ ]\n  Task", 0, true, "- [x]\n  Task")]
    [InlineData("1. [X]\r\n   Ordered", 0, false, "1. [ ]\r\n   Ordered")]
    [InlineData("前言\r- [ ]\r  清单\r\n", 1, true, "前言\r- [x]\r  清单\r\n")]
    [InlineData("- [ ] Task\n~~~\n- [ ]\r  Task\n~~~\r\n- [ ]\n  Task", 5, true,
        "- [ ] Task\n~~~\n- [ ]\r  Task\n~~~\r\n- [x]\n  Task")]
    public void AContinuationLabelsOnlyItsOwnMarker(string source, int row, bool done, string expected) =>
        Assert.Equal(expected, TranscriptMarkdown.SetRenderedTask(source, row, done));

    [Theory]
    [InlineData("- [ ]\nUnrelated")]
    [InlineData("- [ ]\n\n  Later")]
    [InlineData("- [ ]\n  - [ ] Child")]
    [InlineData("- [ ]\n  ~~~md\n  Example\n  ~~~")]
    [InlineData("- [ ]\n  \t")]
    [InlineData("- [x]\n  Already done")]
    public void NonProseAndStaleContinuationsCannotAuthorizeAnEdit(string source) =>
        Assert.Null(TranscriptMarkdown.SetRenderedTask(source, 0, true));

    [Theory]
    [InlineData("~~~md\n- [ ]\n  Example\n~~~")]
    [InlineData("---\r\n- [ ]\r\n  example\r\n---")]
    public void ContinuationsInHiddenOrLiteralBlocksStayInert(string source) =>
        Assert.Null(TranscriptMarkdown.SetRenderedTask(source, 1, true));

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
