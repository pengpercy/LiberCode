using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Core.Tests;

// Frozen T3 packages/shared/src/markdownWindowsPaths.test.ts at 15a3ce8.
public sealed class T3MarkdownWindowsPathTests
{
    private const string AuthoredPath = @"C:\R&D folder\.t3\shot.png";
    private const string CopiedProse = @"C\:\proj\\\_\_init\_\_.py and C:\me\.t3\shot.png";
    private const string VisibleProse = @"C:\proj\__init__.py and C:\me\.t3\shot.png";

    [Theory] // :7–20, two actual native destination consumers. No T3 definition AST exists.
    [InlineData(false)]
    [InlineData(true)]
    public void AngleDestinationPreservesDriveSeparatorsAndBareAmpersand(bool image)
    {
        var source = $"{(image ? "!" : "")}[shot](<{AuthoredPath}>)";
        if (image)
        {
            Assert.True(TryReadInlineImage(source, 0, out var alt, out var target, out var end));
            Assert.Equal(source.Length, end);
            Assert.Equal("shot", alt);
            Assert.Equal(AuthoredPath, MarkdownFileLinks.Parse(target)?.Path);
        }
        else
        {
            Assert.True(TryReadInlineLink(source, 0, out var link));
            Assert.Equal(AuthoredPath, link.Destination);
            Assert.Equal(AuthoredPath, MarkdownFileLinks.Parse(link.Destination)?.Path);
        }
    }

    [Fact] // :22–27, native find projection of visible prose.
    public void CopiedDriveColonOptsOutAndDecodesMarkdownEscapesOnce()
    {
        Assert.Equal(VisibleProse, ThreadFind.VisibleMarkdown(CopiedProse));
        Assert.Equal(CopiedProse, ThreadFind.VisibleMarkdown("\u0060" + CopiedProse + "\u0060"));
    }

    [Fact]
    public void KnownStructuredWindowsPathUsesOnePercentDecodeAndNeverInfersAFile()
    {
        const string href = @"C:\R%2526D folder\.t3\shot.png";
        const string once = @"C:\R%26D folder\.t3\shot.png";
        Assert.Equal(once, MarkdownFileLinks.Parse(href)?.Path);
        Assert.Null(ResolveFileReference(href, []));
        var exact = new InlineFileReference("shot.png", once, null, "", "PNG");
        var tooFar = new InlineFileReference("shot.png", AuthoredPath, null, "", "PNG");
        Assert.Null(ResolveFileReference(href, [tooFar]));
        Assert.Equal(exact, ResolveFileReference(href, [exact, tooFar]));
    }
}
