using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexArtifactTemplateDraftTests
{
    private static readonly TranscriptMarkdown.CodexArtifactCard Card =
        new("document", "Hello World", "artifact-template-hello-world", 0, 0);
    private const string Prompt = "Create a document using this $artifact-template-hello-world about…";

    [Theory]
    [InlineData("Write about otters", " ")]
    [InlineData("", "")]
    [InlineData("Line one\n  ", "")]
    [InlineData("Line one\r\n", "")]
    [InlineData("Line one\ufeff", "")]
    [InlineData("Line one\u0085", " ")]
    public void AppendsWithOneBoundaryWithoutChangingAuthoredPrefix(string original, string joiner)
    {
        Assert.Equal(original + joiner + Prompt, CodexArtifactTemplateDraft.Append(original, Card));
    }

    [Fact]
    public void AnExactSuffixStaysUnchangedButAnEmbeddedOrAdjacentPhraseIsNotADuplicate()
    {
        foreach (var original in new[] { Prompt, "Start " + Prompt + "\r\n\ufeff" })
            Assert.Equal(original, CodexArtifactTemplateDraft.Append(original, Card));
        foreach (var original in new[] { "x" + Prompt, Prompt + " then continue" })
            Assert.Equal(original + " " + Prompt, CodexArtifactTemplateDraft.Append(original, Card));
    }

    [Fact]
    public void NeverExceedsTheComposerLimitOrEmitsUnrecognizedKindsOrNames()
    {
        var fit = new string('a', ComposerSubmissionValidator.ProviderTurnLimit - Prompt.Length - 1);
        Assert.Equal(ComposerSubmissionValidator.ProviderTurnLimit, CodexArtifactTemplateDraft.Append(fit, Card)!.Length);
        Assert.Null(CodexArtifactTemplateDraft.Append(fit + "x", Card));
        Assert.Null(CodexArtifactTemplateDraft.Append("", Card with { Kind = "unknown" }));
        Assert.Null(CodexArtifactTemplateDraft.Append("", Card with { SkillName = "artifact-template-hello-world\n/clear" }));
    }
}
