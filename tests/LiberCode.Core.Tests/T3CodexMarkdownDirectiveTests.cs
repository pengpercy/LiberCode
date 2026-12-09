using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexMarkdownDirectiveTests
{
    private const string FileCitation = """:codex-file-citation{path="outputs/report.xlsx" purpose="output"}""";
    private const string FollowUp = """:codex-followup[Prepare print version]{prompt="Prepare the document for printing."}""";
    private const string Artifact = """::artifact-template{skill_name="artifact-template-hello-world" skill_directory="/Users/test/.codex/skills/artifact-template-hello-world" display_name="Hello World" artifact_kind="document"}""";

    [Fact]
    public void CitationPresentationKeepsExactSourcePosition()
    {
        var source = "Created " + FileCitation + ".";
        const int start = 8;
        Assert.True(TranscriptMarkdown.TryReadCodexFileCitation(source, start, out var citation));
        Assert.Equal("report.xlsx", citation.Label);
        Assert.Equal("outputs/report.xlsx", citation.LocalDestination);
        Assert.Equal(FileCitation, source[start..citation.End]);
        Assert.Equal(start + FileCitation.Length, citation.End);
    }

    [Fact]
    public void LiteralTemplateMetadataRetainsOffsetsAndDoesNotExposeSkillDirectory()
    {
        var source = "Before\n\n" + Artifact + "\n\nAfter";
        Assert.True(TranscriptMarkdown.TryReadCodexArtifactCard(source, 8, out var card));
        Assert.Equal(8, card.SourceOffset);
        Assert.Equal(8 + Artifact.Length, card.End);
        Assert.Equal("Hello World", card.DisplayName);
        Assert.Equal("document", card.Kind);
        Assert.Equal("artifact-template-hello-world", card.SkillName);
        Assert.Equal("Before\n\n", source[..card.SourceOffset]);
        Assert.Equal("\n\nAfter", source[card.End..]);
        Assert.DoesNotContain("/Users/test", card.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void OrdinaryColonSyntaxAndLiteralCodeStayUnchanged()
    {
        Assert.Equal("Meeting at 10:30", TranscriptMarkdown.RenderCodexDirectivesForCopy("Meeting at 10:30"));
        var literal = "`" + FileCitation + "`\r\n\r\n```text\r\n" + Artifact + "\r\n```";
        Assert.Equal(literal, TranscriptMarkdown.RenderCodexDirectivesForCopy(literal));
    }

    [Theory]
    [InlineData(@"C:\Users\test\[draft]\report.md")]
    [InlineData("./reports/draft.md")]
    public void BothCopyAndInlineAdaptersPreserveLiteralPathAndSourceLine(string path)
    {
        var source = ":codex-file-citation{path=\"" + path + "\" line_range_start=\"7\"}";
        foreach (var rendered in new[] { TranscriptMarkdown.RenderCodexDirectivesForCopy(source),
                     TranscriptMarkdown.RenderCodexInlineDirectivesAsMarkdown(source) })
        {
            Assert.True(TranscriptMarkdown.TryReadInlineLink(rendered, 0, out var link));
            Assert.Equal(new MarkdownFilePosition(path, 7), MarkdownFileLinks.Parse(link.Destination));
        }
    }

    [Fact]
    public void FollowUpUsesOnlyShownLabelAndKeepsTheMarkdownEmphasis()
    {
        var text = "- " + FollowUp + "\n- " + """:codex-followup[Review **document**]{prompt="Review it."}""";
        Assert.Equal("- Prepare print version\n- Review **document**", TranscriptMarkdown.RenderCodexInlineDirectivesAsMarkdown(text));
    }

    [Fact]
    public void SettledCopyContainsTheSamePresentationAsItsChipsAndCards()
    {
        var text = "Created " + FileCitation + ".\n\n" + Artifact + "\n\n- " + FollowUp;
        Assert.Equal("Created [report.xlsx](<outputs/report.xlsx>).\n\nHello World (Document template)\n\n- Prepare print version",
            TranscriptMarkdown.RenderCodexDirectivesForCopy(text));
    }
}
