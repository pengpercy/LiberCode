using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SvgAttachmentPolicyTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-svg-fixture-");
    private const string Passive = """
        <svg xmlns="http://www.w3.org/2000/svg" width="6" height="4" viewBox="0 0 6 4">
          <rect width="6" height="4" fill="#00f"/>
        </svg>
        """;

    [Fact]
    public void DraftSvgRetryRevalidatesExactOwnedBytesAndRejectsActiveVectorData()
    {
        var bytes = Encoding.UTF8.GetBytes(Passive);
        var checksum = Convert.ToHexString(SHA256.HashData(bytes));
        using var truncated = new MemoryStream(bytes[..^1]);
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedDraft(truncated, bytes.LongLength, checksum));
        using var complete = new MemoryStream(bytes);
        Assert.Equal(bytes, StaticSvgAttachmentPreview.ReadOwnedDraft(complete, bytes.LongLength, checksum));
        var replaced = bytes.ToArray();
        replaced[^1] ^= 1;
        using var changed = new MemoryStream(replaced);
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedDraft(changed, bytes.LongLength, checksum));
        var nonPassive = Encoding.UTF8.GetBytes("""
            <svg xmlns="http://www.w3.org/2000/svg" width="6" height="4"><image href="https://example.invalid/image"/></svg>
            """);
        using var remote = new MemoryStream(nonPassive);
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedDraft(remote, nonPassive.LongLength, Convert.ToHexString(SHA256.HashData(nonPassive))));
    }

    // Frozen T3 packages/shared/src/image.test.ts:6–16, all four actual loop entries.
    [Theory]
    [InlineData("image/svg+xml")]
    [InlineData("IMAGE/SVG+XML; charset=utf-8")]
    [InlineData("")]
    [InlineData("application/octet-stream")]
    public async Task SvgPreviewHintNeverBecomesNativeProviderImage(string mime)
    {
        var attachment = Save("diagram.SVG", mime, Passive);
        Assert.True(AttachmentImagePolicy.IsSvgPreviewHint(attachment.Name, attachment.MimeType));
        Assert.False(attachment.IsImage);
        Assert.Equal(Encoding.UTF8.GetBytes(Passive), StaticSvgAttachmentPreview.ReadOwnedSnapshot(attachment, _folder.FullName));
        var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "fixture", "");
        var request = new ProviderTurnRequest(_folder.FullName, "fixture", selection, RuntimeMode.Auto,
            InteractionMode.Default, Attachments: [attachment]);
        using var claude = JsonDocument.Parse(await ProviderAttachmentInput.ClaudeMessageAsync(request, default));
        using var acp = JsonDocument.Parse(await ProviderAttachmentInput.AcpMessageAsync(request, "fixture", 1, default));
        foreach (var content in new[]
        {
            claude.RootElement.GetProperty("message").GetProperty("content"),
            acp.RootElement.GetProperty("params").GetProperty("prompt")
        })
        {
            var block = Assert.Single(content.EnumerateArray());
            Assert.Equal("text", block.GetProperty("type").GetString());
            Assert.Contains(JsonSerializer.Serialize(attachment.FilePath), block.GetProperty("text").GetString());
            Assert.False(block.TryGetProperty("source", out _));
            Assert.False(block.TryGetProperty("data", out _));
        }
    }

    // Frozen T3 image.test.ts:17 and :18. The definitive MIME wins for preview classification.
    [Theory]
    [InlineData("diagram.svg", "application/pdf")]
    [InlineData("photo.png", "image/png")]
    public void DefinitePdfAndPngAreNotSvgPreviews(string name, string mime)
    {
        var attachment = Save(name, mime, Passive);
        Assert.False(AttachmentImagePolicy.IsSvgPreviewHint(name, mime));
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(attachment, _folder.FullName));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<image href='file:///synthetic/private.svg'/>")]
    [InlineData("<image href='https://example.invalid/pixel.png'/>")]
    [InlineData("<use href='#ref'/>")]
    [InlineData("<foreignObject><p>active</p></foreignObject>")]
    [InlineData("<style>rect { fill:url(https://example.invalid/fill) }</style>")]
    [InlineData("<rect width='6' height='4' style='fill:red'/>")]
    [InlineData("<rect width='6' height='4' fill='u&#114;l(https://example.invalid/fill)'/>")]
    [InlineData("<rect width='6' height='4' onload='alert(1)'/>")]
    public void ScriptsReferencesResourcesStylesAndEventsNeverReachSvgRenderer(string active)
    {
        var attachment = Save("diagram.svg", "image/svg+xml",
            $"<svg xmlns='http://www.w3.org/2000/svg' width='6' height='4'>{active}</svg>");
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(attachment, _folder.FullName));
    }

    [Fact]
    public void RejectsDtdProcessingInstructionsForeignSnapshotsAndOversizedBytes()
    {
        var dtd = Save("dtd.svg", "image/svg+xml",
            "<!DOCTYPE svg [<!ENTITY leak SYSTEM 'file:///synthetic/private.svg'>]>" + Passive);
        var instruction = Save("instruction.svg", "image/svg+xml",
            "<?xml-stylesheet href='https://example.invalid/style'?>" + Passive);
        var bound = Save("big.svg", "image/svg+xml", Passive + new string(' ', StaticSvgAttachmentPreview.MaximumBytes));
        var normal = Save("safe.svg", "image/svg+xml", Passive);
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(dtd, _folder.FullName));
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(instruction, _folder.FullName));
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(bound, _folder.FullName));
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(normal, Path.Combine(_folder.FullName, "foreign")));
        Assert.Null(StaticSvgAttachmentPreview.ReadOwnedSnapshot(normal with { FilePath = "file://example.invalid/share/diagram.svg" }, _folder.FullName));
        Assert.False((normal with { MimeType = "image/png" }).IsImage);
        Assert.False(new MessageAttachment("fixture.bmp", "image/bmp", normal.FilePath).IsImage);
        Assert.True(new MessageAttachment("fixture.png", "image/png", normal.FilePath).IsImage);
    }

    private MessageAttachment Save(string name, string mime, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var directory = _folder.CreateSubdirectory(Convert.ToHexString(SHA256.HashData(bytes)));
        var path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, bytes);
        return new(name, mime, path);
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
