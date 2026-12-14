using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownOrderedJoinTests
{
    [Fact]
    public void RemovesOnlyTheTwoCompleteLineEndings()
    {
        foreach (var newline in new[] { "\n", "\r\n", "\r" })
        {
            var text = "1. a" + newline + newline + "b";
            var edit = Assert.IsType<MarkdownOrderedIndentEdit>(
                MarkdownOrderedListIndent.JoinParagraphAtCaret(text, text.Length - 1));
            Assert.Equal(new MarkdownOrderedIndentEdit(4, text.Length - 1, "", 4), edit);
            Assert.Equal("1. ab", text[..edit.Start] + edit.Replacement + text[edit.End..]);
        }
    }

    [Fact]
    public void PreservesTheLastMarkerAndEverythingAfterTheJoin()
    {
        const string before = "1. alpha\n2. 中文";
        const string after = "正文\r\n7. untouched\n   - nested\n";
        const string draft = before + "\r\n\n" + after;
        var edit = Assert.IsType<MarkdownOrderedIndentEdit>(
            MarkdownOrderedListIndent.JoinParagraphAtCaret(draft, before.Length + 3));
        Assert.Equal(before.Length, edit.Caret);
        Assert.Equal(before + after, draft[..edit.Start] + edit.Replacement + draft[edit.End..]);
    }

    [Fact]
    public void RequiresOneBlankLineAndANonemptyTopLevelOrderedItem()
    {
        foreach (var previous in new[]
        {
            "", "a\n\n", "1. a\n", "1. a\n\n\n", "1. a\n \n", "1. \n\n", "- a\n\n",
            "1. a\n   1. b\n\n", "1. [ ] task\n\n", "1. - nested\n\n", "1. 2. nested\n\n", "1. item  \n\n", "1. a\\\n\n",
            "1234567890. a\n\n", "1.     code\n\n", "~~~md\n1. a\n\n", "```\n1. a\n\n"
        })
            Assert.Null(MarkdownOrderedListIndent.JoinParagraphAtCaret(previous + "text", previous.Length));
    }

    [Fact]
    public void LeavesOtherBlocksAndInteriorCaretsToNativeEditing()
    {
        const string prefix = "1. a\n\n";
        foreach (var suffix in new[]
        {
            "", "  indented", "# heading", "> quote", "- bullet", "2. item", "2) item", "1. ", "2.",
            "[ ] task", "* list", "~~~", "heading\n---", "table | head\n---|---", "\u0301mark"
        })
            Assert.Null(MarkdownOrderedListIndent.JoinParagraphAtCaret(prefix + suffix, prefix.Length));
        const string draft = "1. a\r\n\r\ntext";
        foreach (var caret in new[] { -1, 0, 4, 5, 6, 7, 9, draft.Length, draft.Length + 1 })
            Assert.Null(MarkdownOrderedListIndent.JoinParagraphAtCaret(draft, caret));
    }
}
