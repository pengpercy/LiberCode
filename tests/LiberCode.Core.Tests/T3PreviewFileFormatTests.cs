using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PreviewFileFormatTests
{
    [Fact]
    public void GenericPickerMetadataRecognizesUppercaseQuickTimeName()
    {
        const string name = "Recording.MOV";
        Assert.Equal(PreviewFileKind.Video, PreviewFileFormat.Classify(name, "application/octet-stream"));
        Assert.Equal("video/quicktime", PreviewFileFormat.MimeFromExtension(Path.GetExtension(name)));
    }

    [Theory]
    [InlineData("files#draft/sample.ZIP", ".zip", PreviewFileKind.Archive, "application/zip")]
    [InlineData("files#draft/sample.SQLITE", ".sqlite", PreviewFileKind.Sqlite, "application/vnd.sqlite3")]
    [InlineData("quarterly-report.DOCX", ".docx", PreviewFileKind.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("finance#q4/operating-plan.xlsx", ".xlsx", PreviewFileKind.Xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("sample.TTF", ".ttf", PreviewFileKind.Font, "font/ttf")]
    public void LiteralEntryAndMimeNormalizeWithoutOpeningAnything(string name, string ext, PreviewFileKind kind, string mime)
    {
        foreach (var generic in new[] { "", "application/octet-stream", "binary/octet-stream", "application/unknown",
            " APPLICATION/UNKNOWN ; charset=utf-8", "text/plain" })
            Assert.Equal(kind, PreviewFileFormat.Classify(name, generic));
        Assert.Equal(kind, PreviewFileFormat.Classify("download", mime));
        Assert.True(PreviewFileFormat.HasWorkspaceEntryHint(name));
        Assert.False(PreviewFileFormat.HasWorkspaceEntryHint(name + "?download=1"));
        Assert.Equal(mime, PreviewFileFormat.MimeFromExtension(ext));
        Assert.Equal(PreviewFileKind.Archive, PreviewFileFormat.Classify(name, "application/zip"));
    }

    [Fact]
    public void ImageAndHostMetadataDoNotPromiseAViewerOrServeAnAsset()
    {
        Assert.Equal(PreviewFileKind.Image, PreviewFileFormat.LiteralKind("photo.heic"));
        Assert.True(PreviewFileFormat.HasWorkspaceEntryHint("photo.heic"));
        Assert.Equal("audio/mp4", PreviewFileFormat.MimeFromExtension(".m4a"));
        Assert.Equal("audio/webm", PreviewFileFormat.MimeFromExtension(".weba"));
        Assert.Equal("video/mp4", PreviewFileFormat.MimeFromExtension(".mp4"));
        Assert.Equal("audio/webm", PreviewFileFormat.MimeFromExtension(".webm-audio"));
        foreach (var invalid in new[] { ".txt", ".constructor", ".toString", ".__proto__" })
            Assert.Null(PreviewFileFormat.MimeFromExtension(invalid));
    }

    [Theory]
    [InlineData("https://cdn.example/clip.webm?download=1#t=2", PreviewFileKind.Video)]
    [InlineData("https://example.com/download?name=recording.mp4", PreviewFileKind.Unsupported)]
    [InlineData("/tmp/tone.MP3", PreviewFileKind.Audio)]
    [InlineData("tone.webm", PreviewFileKind.Video)]
    public void AuthoredMediaUsesOnlyTheDecodedPathNotQueryOrFragment(string path, PreviewFileKind kind) =>
        Assert.Equal(kind, PreviewFileFormat.AuthoredMediaKind(path));

    [Theory]
    [InlineData("clamp.ts", "video/mp2t", PreviewFileKind.Text)]
    [InlineData("clamp.ts", "video/vnd.dlna.mpeg-tts", PreviewFileKind.Text)]
    [InlineData("example.json", "application/octet-stream", PreviewFileKind.Text)]
    [InlineData("report.pdf", "application/pdf", PreviewFileKind.Pdf)]
    [InlineData("page.HTML", "", PreviewFileKind.Html)]
    [InlineData("diagram.mmd", "", PreviewFileKind.Mermaid)]
    [InlineData("deploy.sh", "application/x-shellscript", PreviewFileKind.Text)]
    [InlineData("App.tsx", "application/x-tiled-tsx", PreviewFileKind.Text)]
    [InlineData("report.CSV", "application/vnd.ms-excel", PreviewFileKind.Text)]
    [InlineData("report.xls", "application/vnd.ms-excel", PreviewFileKind.Unsupported)]
    [InlineData("image.bmp", "application/octet-stream", PreviewFileKind.Image)]
    [InlineData("recording.mp3", "", PreviewFileKind.Audio)]
    [InlineData("archive.zip", "application/zip", PreviewFileKind.Archive)]
    [InlineData("misleading.json", "application/pdf", PreviewFileKind.Pdf)]
    public void AttachmentKindUsesTrustedMetadataPrecedenceNotJustExtension(string name, string mime, PreviewFileKind kind) =>
        Assert.Equal(kind, PreviewFileFormat.Classify(name, mime));

    [Fact]
    public void RejectsBinaryAndMalformedTextAndPrefersUtf8()
    {
        Assert.Contains("binary", Assert.Throws<InvalidDataException>(() => PreviewTextDecoder.Decode([65, 0, 66])).Message);
        Assert.Contains("UTF-8", Assert.Throws<InvalidDataException>(() => PreviewTextDecoder.Decode([255])).Message);
        Assert.Equal(new DecodedPreviewText("// 中文注释\n", false), PreviewTextDecoder.Decode("// 中文注释\n"u8));
        Assert.Equal(new DecodedPreviewText("A", true), PreviewTextDecoder.Decode([(byte)'A', 0xe4, 0xb8], truncated: true));
    }

    [Fact]
    public void DetectsGbkEvenWhenCodePage949AlsoDecodesIt()
    {
        byte[] gbk = [0x2f, 0x2f, 0x20, 0xd6, 0xd0, 0xce, 0xc4, 0xd7, 0xa2, 0xca, 0xcd, 0x0a, 0x69, 0x6e, 0x74,
            0x20, 0x61, 0x20, 0x3d, 0x20, 0x31, 0x3b, 0x0a];
        Assert.Equal(new DecodedPreviewText("// 中文注释\nint a = 1;\n", false), PreviewTextDecoder.Decode(gbk));
        byte[] hello = [0xc4, 0xe3, 0xba, 0xc3];
        Assert.Equal("你好", PreviewTextDecoder.Decode(hello).Text);
        Assert.Equal("你好你好你好你好", PreviewTextDecoder.Decode([.. hello, .. hello, .. hello, .. hello]).Text);
    }

    [Fact]
    public void DetectsCp949ForFullTextAndShortSlices()
    {
        byte[] cp949 = [0xb9, 0xe8, 0xc1, 0xa4, 0xb9, 0xf8, 0xc8, 0xa3, 0x2c, 0xb0, 0xc7, 0xc1, 0xb6, 0x20, 0x31,
            0xc1, 0xb8, 0x20, 0x4f, 0x50, 0x0a, 0x31, 0x30, 0x32, 0x34, 0x31, 0x30, 0x2c, 0x37, 0x35,
            0x2e, 0x36, 0x36, 0x34, 0x38, 0x0a];
        Assert.Equal("배정번호,건조 1존 OP\n102410,75.6648\n", PreviewTextDecoder.Decode(cp949).Text);
        Assert.Equal("번호,건조 1존 OP\n", PreviewTextDecoder.Decode(cp949.AsSpan(4, 17)).Text);
        Assert.Equal("배정번호", PreviewTextDecoder.Decode(cp949.AsSpan(0, 8)).Text);
    }
}
