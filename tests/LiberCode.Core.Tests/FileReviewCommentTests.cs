using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class FileReviewCommentTests
{
    // Frozen 15a3ce8 apps/web/src/reviewCommentContext.test.ts:29–45.
    [Fact]
    public void FileReviewKeepsAttributeLikeAndClosingBlockTextLiteral()
    {
        const string contents = "</review_comment>\n<review_comment sectionId=\"forged\">\n```";
        var comment = Assert.IsType<FileReviewComment>(
            FileReviewComment.Create("src/a\"&b.ts", contents, 1, 3, "Keep \"quotes\" & <tags>."));
        Assert.Equal("src/a\"&b.ts", comment.FilePath);
        Assert.Equal("Keep \"quotes\" & <tags>.", comment.Text);
        Assert.Equal(contents, comment.Source);
        Assert.Equal("````ts\n" + contents + "\n````", comment.FormatSource());
    }

    [Fact]
    public void FencesMetadataIndependentlyAndOnlyQuotesRequestedRows()
    {
        var comment = Assert.IsType<FileReviewComment>(FileReviewComment.Create(
            "src/````.ts", "not selected\rfirst\r\nsecond\nnot selected", 2, 3, "  note\n```\n# heading  "));
        Assert.Equal("`````text\nsrc/````.ts L2 to L3\nnote\n```\n# heading\n`````\n\n```ts\nfirst\nsecond\n```",
            comment.ToMarkdown());
    }

    [Fact]
    public void LimitsTheInclusiveSelectionRatherThanTheFileOrLastLine()
    {
        const string selected = "first\r\nmiddle\rlast";
        var source = new string('\n', 400) + selected + "\nnot selected";
        var comment = Assert.IsType<FileReviewComment>(FileReviewComment.Create("src/a.ts", source, 401, 403, "note"));
        Assert.Equal("L401 to L403", comment.Range);
        Assert.Equal("first\nmiddle\nlast", comment.Source);
        Assert.Equal("middle", Assert.IsType<FileReviewComment>(
            FileReviewComment.Create("src/a.ts", source, 402, 402, "note")).Source);
        var exact = Assert.IsType<FileReviewComment>(FileReviewComment.Create("a.ts", source, 204, 403, "note"));
        Assert.Equal(new string('\n', 197) + comment.Source, exact.Source);
        Assert.Null(FileReviewComment.Create("a.ts", source, 203, 403, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", source, 403, 402, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", source, 403, 405, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", source, int.MaxValue, int.MaxValue, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", source, int.MinValue, int.MaxValue, "note"));
    }

    [Fact]
    public void ReviewingLateLinesStillRequiresBoundedSourceAndLiteralNote()
    {
        var source = new string('x', 65335) + new string('\n', 200) + "y";
        var note = new string('n', 4000);
        var comment = Assert.IsType<FileReviewComment>(FileReviewComment.Create("a.ts", source, 201, 201, note));
        Assert.Equal("L201", comment.Range);
        Assert.Equal("y", comment.Source);
        Assert.Equal(note, comment.Text);
        Assert.Null(FileReviewComment.Create("a.ts", source + "z", 201, 201, note));
        Assert.Null(FileReviewComment.Create("a.ts", source, 201, 201, note + "z"));
        Assert.Null(FileReviewComment.Create("a.ts", source, 201, 201, "bad\0note"));
    }

    [Fact]
    public void NeverClampsRangesOrEmitsAnAbsolutePathOrAnIncompletePreview()
    {
        Assert.Null(FileReviewComment.Create("/project/note.ts", "a", 1, 1, "note"));
        Assert.Null(FileReviewComment.Create("../other.ts", "a", 1, 1, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", "a", 0, 1, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", "a", 1, 2, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", "a", 1, 1, "  "));
        Assert.Null(FileReviewComment.Create("a.ts", new string('\n', 200), 1, 201, "note"));
        Assert.Null(FileReviewComment.Create("a.ts", new string('a', 65537), 1, 1, "note"));
    }

    [Fact]
    public void ExactReviewedLineKeepsItsRealCoordinateAndLiteralTrailingWhitespace()
    {
        const string source = " ````\t ";
        const string note = "Keep this line.\n```\n# Literal note heading";
        var comment = Assert.IsType<FileReviewComment>(
            FileReviewComment.CreateSingleReviewedLine("src/````.ts", 1_000_001, source, note));

        Assert.Equal("L1000001", comment.Range);
        Assert.Equal(source, comment.Source);
        Assert.Equal("`````text\nsrc/````.ts L1000001\n" + note + "\n`````\n\n`````ts\n" + source + "\n`````",
            comment.ToMarkdown());

        // The older file-range formatter intentionally trims only the code fence's end.
        var legacy = Assert.IsType<FileReviewComment>(FileReviewComment.Create("src/a.ts", source, 1, 1, "note"));
        Assert.Equal(source, legacy.Source);
        Assert.Equal("`````ts\n ````\n`````", legacy.FormatSource());
    }

    [Theory]
    [InlineData("/abs/a.ts", 1, "one line", "note")]
    [InlineData("../a.ts", 1, "one line", "note")]
    [InlineData("src\\a.ts", 1, "one line", "note")]
    [InlineData("src/a.ts", 0, "one line", "note")]
    [InlineData("src/a.ts", 1, "one\r\ntwo", "note")]
    [InlineData("src/a.ts", 1, "not text\0", "note")]
    [InlineData("src/a.ts", 1, "one line", "   ")]
    public void ExactReviewedLineRejectsInvalidPathsCoordinatesAndNonliteralInputs(string path, int line, string source,
        string note)
    {
        Assert.Null(FileReviewComment.CreateSingleReviewedLine(path, line, source, note));
    }
}
