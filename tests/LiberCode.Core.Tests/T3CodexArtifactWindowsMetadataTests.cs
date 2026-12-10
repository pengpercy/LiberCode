using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexArtifactWindowsMetadataTests
{
    [Fact]
    public void WindowsArtifactDirectoryIsRecognizedCrossPlatformButNotRetainedInCard()
    {
        const string directive = """::artifact-template{artifact_kind="image" display_name="Reference image" gallery_kind="product-design" skill_directory="C:\fixture\skills\artifact-template-reference-image" skill_name="artifact-template-reference-image"}""";

        Assert.True(TranscriptMarkdown.TryReadCodexArtifactCard(directive, 0, out var card));
        Assert.Equal("image", card.Kind);
        Assert.Equal("Reference image", card.DisplayName);
        Assert.Equal("artifact-template-reference-image", card.SkillName);
        Assert.Equal(directive.Length, card.End);
        Assert.DoesNotContain("fixture", card.ToString(), StringComparison.Ordinal);
    }
}
