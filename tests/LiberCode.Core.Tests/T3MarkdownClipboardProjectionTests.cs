using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MarkdownClipboardProjectionTests
{
    [Theory]
    [InlineData("# Literal **heading**", @"\# Literal **heading**")]
    [InlineData("- Literal *item*", @"\- Literal *item*")]
    [InlineData("3) Literal item", @"3\) Literal item")]
    [InlineData("1. Literal item", @"1\. Literal item")]
    [InlineData("#123 is a reference", "#123 is a reference")]
    public void GeneratedInlineLabelsDoNotBecomeBlockMarkupWhenCopied(string label, string expected)
    {
        var source = $":codex-followup[{label}]{{prompt=\"fixture\"}}";
        var copied = TranscriptMarkdown.RenderCodexDirectivesForCopy(source);

        Assert.Equal(expected, copied);
        Assert.Equal(0, TranscriptMarkdown.HeadingLevel(copied));
        Assert.Null(TranscriptMarkdown.ListMarker(copied));
    }

    [Fact]
    public void ProjectedArtifactTitleStaysLiteralButRealBlocksAndCodeStayByteIdentical()
    {
        const string artifact = """::artifact-template{skill_name="artifact-template-fixture" skill_directory="/fixture" display_name="2. A file" artifact_kind="document"}""";
        const string authored = "# Real heading\r\n\r\n- Real list\r\n\r\n````txt\r\n```js\r\na()\r\n\r\n\r\nb()  \r\n```\r\n````";
        var copied = TranscriptMarkdown.RenderCodexDirectivesForCopy(artifact + "\r\n\r\n" + authored);

        Assert.Equal(@"2\. A file (Document template)" + "\r\n\r\n" + authored, copied);
        Assert.DoesNotContain("/fixture", copied, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthorProvidedBareAddressesAndEscapedLinkLabelsStayAsWritten()
    {
        const string source = """
            https://docs.example.invalid/wiki/Straße

            [array\[index\]](https://docs.example.invalid/)
            """;
        Assert.Equal(source, TranscriptMarkdown.RenderCodexDirectivesForCopy(source));
    }
}
