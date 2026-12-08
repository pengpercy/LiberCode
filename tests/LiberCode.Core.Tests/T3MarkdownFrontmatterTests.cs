using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Core.Tests;

// Frozen T3 packages/shared/src/markdownFrontmatter.test.ts:6–18 (15a3ce8).
public sealed class T3MarkdownFrontmatterTests
{
    [Fact]
    public void LeadingFrontmatterMasksExactCrLfBytesAndLeavesTaskPositionUnchanged()
    {
        const string source = "---\r\nname: skill\r\n---\r\n# Skill\n- [ ] item\n";
        var masked = MaskMarkdownFrontmatter(source);
        Assert.Equal("   \r\n           \r\n   \r\n# Skill\n- [ ] item\n", masked);
        Assert.Equal(source.IndexOf("[ ]", StringComparison.Ordinal), masked.IndexOf("[ ]", StringComparison.Ordinal));
        Assert.Equal(new[] { "Skill", "item" }, ThreadFind.VisibleMarkdownBlocks(source));
    }

    [Theory]
    [InlineData("---\na: 1\n")]
    [InlineData("# A\n---\nb\n---\n")]
    [InlineData("---\na: 1\n----\n")]
    public void UnterminatedNonleadingAndFakeClosingFencesAreNotMasked(string raw) =>
        Assert.Same(raw, MaskMarkdownFrontmatter(raw));

    [Fact]
    public void BomDotsTabsAndLoneCrPreserveCodeLineAndUtf16OffsetsWithoutParsingContent()
    {
        const string fence = "\u0060\u0060\u0060";
        const string source = "\uFEFF---\t\runknown: [label](https://fixture.invalid/ignored) 🚀\r... \t\r" +
            fence + "ts\nconst x = 1;\n" + fence;
        var masked = MaskMarkdownFrontmatter(source, out var end);
        Assert.Equal(source.Length, masked.Length);
        Assert.Equal(source.IndexOf("...", StringComparison.Ordinal) + 5, end);
        Assert.Equal(source[end..], masked[end..]);
        Assert.Equal(3, Array.FindIndex(SplitLines(masked), line => ReadFence(line) is not null));
        Assert.Equal(new[] { "const x = 1;" }, ThreadFind.VisibleMarkdownBlocks(source));
        Assert.Empty(LinkDestinations(source));
    }
}
