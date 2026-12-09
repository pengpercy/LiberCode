using LiberCode.Core.Orchestration;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativePreviewMetadataPresentationTests
{
    // Frozen T3 apps/mobile/src/lib/filePreview.test.ts:577,586.
    // File kinds here are display metadata, never authorization to load/play.
    [Fact]
    public void ExtensionlessPdfUsesDeclaredMimeButLiteralNamesDoNotConsumeUriSuffixes()
    {
        Assert.Equal(PreviewFileKind.Pdf, PreviewFileFormat.Classify("download", "APPLICATION/PDF; charset=binary"));
        Assert.Equal(PreviewFileKind.Unsupported, PreviewFileFormat.Classify("report.pdf?signature=fixture#page=2"));
    }

    [Theory]
    [InlineData("sound.MP3", null, PreviewFileKind.Audio, SentAttachmentKind.File)]
    [InlineData("sound", "audio/wav", PreviewFileKind.Audio, SentAttachmentKind.Audio)]
    [InlineData("file.zip", null, PreviewFileKind.Archive, SentAttachmentKind.File)]
    public void DistinguishesPreviewKindFromSentAttachmentBadge(string name, string? mime,
        PreviewFileKind preview, SentAttachmentKind badge)
    {
        Assert.Equal(preview, PreviewFileFormat.Classify(name, mime));
        Assert.Equal(badge, SentAttachmentPresentation.Classify(mime));
    }
}
