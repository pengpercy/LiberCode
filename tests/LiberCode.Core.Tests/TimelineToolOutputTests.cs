using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TimelineToolOutputTests
{
    [Fact]
    public void ShortOutputIsUntouchedAndMissingOutputStaysMissing()
    {
        const string text = "正常\r\n\tcompleted  👩🏽‍💻";
        Assert.Same(text, TimelineToolOutput.RetainTail(text));
        Assert.Null(TimelineToolOutput.RetainTail(null));
        Assert.Equal("", TimelineToolOutput.RetainTail(""));
    }

    [Fact]
    public void LineCapRetainsCompleteQuieterTailAndDoesNotSplitCrLf()
    {
        var output = TimelineToolOutput.RetainTail("older\r\ndiscard\r\nfirst\r\nlast", maxCharacters: 40, maxLines: 3);
        Assert.Equal("…\nfirst\r\nlast", output);
        output = TimelineToolOutput.RetainTail("old\r\nretain", maxCharacters: 9);
        Assert.Equal("…\nretain", output);
        Assert.Same(output, TimelineToolOutput.RetainTail(output, maxCharacters: 9));
    }

    [Fact]
    public void OversizedFinalLineDoesNotSplitEmojiOrCombiningTextElements()
    {
        const string emoji = "👩🏽‍💻";
        Assert.Equal("…\nend", TimelineToolOutput.RetainTail(new string('x', 100) + emoji + "end", maxCharacters: 6));
        Assert.Equal("…\ne\u0301!", TimelineToolOutput.RetainTail(new string('x', 100) + "e\u0301!", maxCharacters: 5));
        Assert.Equal("…\n!", TimelineToolOutput.RetainTail(new string('x', 100) + "e\u0301!", maxCharacters: 4));
    }

    [Fact]
    public void LargeTailStaysWithinBothBudgetsAndKeepsFinalLine()
    {
        var raw = string.Concat(Enumerable.Repeat(new string('a', 300) + "\r\n", 2000)) + "last";
        var tail = Assert.IsType<string>(TimelineToolOutput.RetainTail(raw));
        Assert.StartsWith(TimelineToolOutput.TruncationMarker, tail);
        Assert.True(tail.Length <= TimelineToolOutput.MaximumCharacters);
        Assert.True(tail.Count(c => c == '\n') < TimelineToolOutput.MaximumLines);
        Assert.EndsWith("\r\nlast", tail);
    }

    [Fact]
    public void ChangedPathsAreBoundedDisplayLabelsNotFileActions()
    {
        var paths = new[] { "src/文件.cs", "src/文件.cs", "", "new\nline", "bad\0path", "a\u202Eb",
            new string('x', TimelineToolOutput.MaximumPathCharacters + 1) }
            .Concat(Enumerable.Range(0, 200).Select(i => $"source/{i}.cs")).ToArray();
        var retained = Assert.IsAssignableFrom<IReadOnlyList<string>>(TimelineToolOutput.RetainChangedFiles(paths));
        Assert.Equal(TimelineToolOutput.MaximumChangedFiles, retained.Count);
        Assert.Equal("src/文件.cs", retained[0]);
        Assert.Equal("source/126.cs", retained[^1]);
    }

    [Fact]
    public void OnlyExactOrUnambiguousPreexistingReferencesCanOpen()
    {
        InlineFileReference one = new("same.cs", "/one/same.cs", null, "", "");
        InlineFileReference two = new("same.cs", "/two/same.cs", null, "", "");
        InlineFileReference unique = new("other.cs", "/source/other.cs", null, "", "");
        InlineFileReference[] refs = [one, two, unique];
        var activity = new TurnActivityItem("id", ActivityKind.FileEdit, "same.cs", "", "");
        Assert.Null(TimelineToolOutput.MatchReferencedFile(activity, refs));
        Assert.Same(two, TimelineToolOutput.MatchReferencedFile(activity with { ChangedFiles = ["/two/same.cs"] }, refs));
        Assert.Same(unique, TimelineToolOutput.MatchReferencedFile(activity with { Title = "other.cs" }, refs));
        Assert.Null(TimelineToolOutput.MatchReferencedFile(activity with { Title = "modified other.cs" }, refs));
        Assert.Null(TimelineToolOutput.MatchReferencedFile(activity with { Title = "other.cs", ChangedFiles = ["../../other.cs"] }, refs));
        Assert.Null(TimelineToolOutput.MatchReferencedFile(activity with { Title = "other.cs", Kind = ActivityKind.Command }, refs));
    }
}
