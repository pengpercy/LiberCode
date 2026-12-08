using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Core.Tests;

// Frozen T3 packages/shared/src/markdownListIndentation.test.ts (15a3ce8).
public sealed class T3MarkdownListLayoutTests
{
    private const string Fence = "\u0060\u0060\u0060";

    [Fact] // :27–40
    public void SameLineOverIndentOnlyChangesListGutterAndKeepsProse()
    {
        const string raw = "why did you do this?\n\n-       for (const step of rest.steps) {\n-           if (step.request.body) {\n" +
            "-               step.request.body = \"<redacted>\";\n-           }\n-       }";
        Assert.Equal(new[] { "why did you do this?", "for (const step of rest.steps) {", "if (step.request.body) {",
            "step.request.body = \"<redacted>\";", "}", "}" }, ThreadFind.VisibleMarkdownBlocks(raw));
        var index = 2;
        var first = Assert.IsType<NativeListItem>(ReadNativeListItem(SplitLines(raw), ref index));
        Assert.Null(Assert.Single(first.Blocks).FenceLanguage);
    }

    [Fact] // :42–57, inline link and literal tabs; no reference definitions.
    public void BlankLinesKeepSeparateRecoveredBlocksAndFenceRetainsLiteralTabs()
    {
        var index = 0;
        const string raw = "-       **first block**\n\n        [second block](https://example.com)";
        var rows = SplitLines(raw);
        var item = Assert.IsType<NativeListItem>(ReadNativeListItem(rows, ref index));
        Assert.Equal(rows.Length, index);
        Assert.Equal(new[] { "**first block**", "[second block](https://example.com)" }, item.Blocks.Select(block => block.Text));
        Assert.Equal(new[] { "first block", "second block" }, ThreadFind.VisibleMarkdownBlocks(raw));
        index = 0;
        rows = SplitLines("-       first\n\n        " + Fence + "\n        \tcode\n        " + Fence);
        item = Assert.IsType<NativeListItem>(ReadNativeListItem(rows, ref index));
        Assert.Equal(new NativeListBlock("\tcode", "", 2), item.Blocks[1]);
    }

    [Fact] // :59–65
    public void FencedCodeInsideAListItemKeepsLanguageAndDoesNotBecomeAnInlineSpan()
    {
        const string raw = "- " + Fence + "ts\n  const value = 1;\n  " + Fence;
        var index = 0;
        var item = Assert.IsType<NativeListItem>(ReadNativeListItem(SplitLines(raw), ref index));
        Assert.Equal(new NativeListBlock("const value = 1;", "ts", 0), Assert.Single(item.Blocks));
        Assert.Equal("const value = 1;", ThreadFind.VisibleMarkdown(raw));
    }

    [Fact] // Local static viewer; no document mutation, callbacks, or editor offsets.
    public void StaticTaskStatesKeepNestedAndDuplicateLabelsSearchableButDoNotIndexMarkers()
    {
        const string raw = "- [ ] Same\n  - [X] Same\n- [ ]\n  Task\n- [x] **Wrapped**\n  onto two lines\n- [x]NotTask";
        var rows = SplitLines(raw);
        var index = 0;
        var items = new List<NativeListItem>();
        while (ReadNativeListItem(rows, ref index) is { } item) items.Add(item);
        Assert.Equal(new bool?[] { false, true, false, true, null }, items.Select(item => item.TaskChecked));
        Assert.Equal(2, items[1].Indent);
        Assert.Equal(new[] { "Same", "Same", "Task", "Wrapped\nonto two lines", "[x]NotTask" }, ThreadFind.VisibleMarkdownBlocks(raw));
    }

    [Fact]
    public void OpenListFenceDoesNotCreateNestedTasksOrConsumeOutsideTheList()
    {
        const string raw = "- " + Fence + "md\n  - [ ] literal\n  \tcode\noutside prose";
        var index = 0;
        var item = Assert.IsType<NativeListItem>(ReadNativeListItem(SplitLines(raw), ref index));
        Assert.Equal(new NativeListBlock("- [ ] literal\n\tcode", "md", 0), Assert.Single(item.Blocks));
        Assert.Null(item.TaskChecked);
        Assert.Equal(3, index);
        Assert.Equal(new[] { "- [ ] literal\n\tcode", "outside prose" }, ThreadFind.VisibleMarkdownBlocks(raw));
    }
}
