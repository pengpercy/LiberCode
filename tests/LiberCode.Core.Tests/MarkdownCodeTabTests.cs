using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownCodeTabTests
{
    [Theory]
    [InlineData("one\ntwo\nthree", 1, 9, false, "  one\n  two\n  three", 3, 15)]
    [InlineData("  one\n  two", 2, 9, true, "one\ntwo", 0, 5)]
    [InlineData("one\ntwo", 0, 7, true, "one\ntwo", 0, 7)]
    [InlineData("  a\n  b", 2, 5, true, "a\nb", 0, 2)]
    [InlineData("one\ntwo", 7, 0, false, "  one\n  two", 11, 2)]
    [InlineData("one\ntwo", 0, 4, false, "  one\ntwo", 2, 6)]
    [InlineData("a\n\nb", 0, 4, false, "  a\n\n  b", 2, 8)]
    [InlineData("a\r\n\r\nb", 0, 6, false, "  a\r\n\r\n  b", 2, 10)]
    [InlineData("\ta\n b\n  c", 9, 0, true, "a\nb\nc", 5, 0)]
    [InlineData("abc", 1, 1, false, "a  bc", 3, 3)]
    [InlineData("  abc", 1, 1, true, "abc", 0, 0)]
    [InlineData("    ~~~", 0, 7, true, "    ~~~", 0, 7)]
    public void ShiftOneBlockWithOrientedSelection(string code, int anchor, int head, bool outdent,
        string expected, int mappedAnchor, int mappedHead)
    {
        const string prefix = "before\n~~~ts\n";
        const string suffix = "\n~~~\nafter";
        var full = prefix + code + suffix;
        var edit = Assert.IsType<MarkdownCodeTabEdit>(
            MarkdownCodeIndentation.Tab(full, prefix.Length + anchor, prefix.Length + head, outdent));
        Assert.Equal(prefix + expected + suffix, full[..edit.Start] + edit.Replacement + full[edit.End..]);
        Assert.Equal((prefix.Length + mappedAnchor, prefix.Length + mappedHead), (edit.Anchor, edit.Head));
    }

    [Theory]
    [InlineData("plain prose", 0, 4)]
    [InlineData("```\na\n```\n```\nb\n```", 4, 14)]
    [InlineData("```\na\n```", 2, 4)]
    [InlineData("```\na\n```", 4, 7)]
    [InlineData("```\ne\u0301\n```", 5, 5)]
    [InlineData("```\na\r\nb\n```", 4, 6)]
    [InlineData("1. a\n2. b", 9, 9)]
    public void DoesNotCaptureUnrelatedOrInvalidSelections(string source, int anchor, int head)
    {
        Assert.Null(MarkdownCodeIndentation.Tab(source, anchor, head, false));
        Assert.Null(MarkdownCodeIndentation.Tab(source, anchor, head, true));
    }
}
