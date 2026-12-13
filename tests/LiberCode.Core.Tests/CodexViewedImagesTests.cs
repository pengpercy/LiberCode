using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexViewedImagesTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "absent-image-view-root");
    private static readonly string First = Path.Combine(Root, "sidebar.png");
    private static readonly string Second = Path.Combine(Root, "topbar.png");
    private static readonly ProviderTurnRequest Request = new(Root, "Show the mockups",
        new("fixture", ProviderDriverKind.Codex, "model", "default"), RuntimeMode.Auto, InteractionMode.Default,
        Attachments: [new("topbar.png", "image/png", Second), new("sidebar.png", "image/png", First)],
        ConversationOwnerId: "local", CodexThreadReuseScope: "scope");

    [Fact]
    public void CompletedViewsCarryOnlyTheSentIndexAndIgnoreDuplicates()
    {
        var images = new CodexViewedImages();
        var one = Assert.IsType<ProviderStreamEvent>(images.Observe(Frame(First), Request, "thread", "turn", true));
        Assert.Equal(1, one.CodexViewedImageIndex);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, one.Kind);
        Assert.Equal(ActivityKind.ReadOrSearch, one.Activity);
        Assert.Equal("turn", one.NativeTurnId);
        Assert.False(one.ToolFailed);
        Assert.Null(one.Image);
        Assert.Null(one.ChangedFiles);
        Assert.Null(one.Detail);
        Assert.DoesNotContain(First, one.ToString(), StringComparison.Ordinal);
        Assert.Null(images.Observe(Frame(First, "again"), Request, "thread", "turn", true));
        Assert.Null(images.Observe(Frame(Second), Request, "thread", "turn", true));
        var two = images.Observe(Frame(Second, "different", extra: ",\"status\":\"completed\""), Request, "thread", "turn", true);
        Assert.Equal(0, two?.CodexViewedImageIndex);
        Assert.NotEqual(one.ActivityId, two?.ActivityId);
    }

    [Theory]
    [InlineData("imageGeneration", "")]
    [InlineData("dynamicToolCall", "")]
    [InlineData("imageView", ",\"status\":\"failed\"")]
    [InlineData("imageView", ",\"status\":\"cancelled\"")]
    [InlineData("imageView", ",\"status\":\"running\"")]
    [InlineData("imageView", ",\"status\":null")]
    [InlineData("imageView", ",\"success\":false")]
    [InlineData("imageView", ",\"failure\":{\"message\":\"not available\"}")]
    [InlineData("imageView", ",\"error\":{}")]
    [InlineData("imageView", ",\"path\":\"other.png\"")]
    public void FailedAmbiguousAndUnrelatedPayloadsNeverCount(string kind, string extra)
    {
        var images = new CodexViewedImages();
        Assert.Null(images.Observe(Frame(First, kind: kind, extra: extra), Request, "thread", "turn", true));
    }

    [Fact]
    public void TheExactOwnedLocalRequestAndTerminalNotificationAreRequired()
    {
        var images = new CodexViewedImages();
        var frame = Frame(First);
        Assert.Null(images.Observe(frame, Request, "thread", "turn", false));
        Assert.Null(images.Observe(frame, Request, "foreign", "turn", true));
        Assert.Null(images.Observe(frame, Request, "thread", "foreign", true));
        Assert.Null(images.Observe(Frame(First, method: "item/started"), Request, "thread", "turn", true));
        Assert.Null(images.Observe(Frame(First, rpc: true), Request, "thread", "turn", true));
        Assert.Null(images.Observe(Frame(First, ""), Request, "thread", "turn", true));
        Assert.Null(images.Observe(Frame(First, new string('a', 257)), Request, "thread", "turn", true));
        foreach (var invalid in new[]
        {
            Request with { IsDelegated = true }, Request with { Attachments = null },
            Request with { ConversationOwnerId = "" }, Request with { CodexThreadReuseScope = null },
            Request with { Selection = Request.Selection with { Driver = ProviderDriverKind.Claude } },
            Request with { Launch = new ProviderLaunch("unused", [], new Dictionary<string, string>(), new("remote", "/w")) }
        }) Assert.Null(images.Observe(frame, invalid, "thread", "turn", true));
    }

    [Fact]
    public void NoFilenameGuessRemotePathOrOtherAttachmentType()
    {
        var images = new CodexViewedImages();
        foreach (var path in new[] { "sidebar.png", Path.Combine(Root, "other", "sidebar.png"),
            Path.Combine(Root, ".", "sidebar.png"), First.ToUpperInvariant(), "https://example.invalid/sidebar.png",
            @"\\host\share\sidebar.png", new string('x', 4097) })
            Assert.Null(images.Observe(Frame(path), Request, "thread", "turn", true));
        foreach (var wrong in new MessageAttachment[]
        {
            new("sidebar.png", "application/octet-stream", First), new("sidebar.svg", "image/png", First),
            new("sidebar.png", "image/png", "https://example.invalid/sidebar.png"),
            new("sidebar.png", "image/png", @"\\host\share\sidebar.png")
        })
            Assert.Null(images.Observe(Frame(wrong.FilePath), Request with { Attachments = [wrong] }, "thread", "turn", true));
    }

    private static JsonElement Frame(string path, string id = "read", string kind = "imageView",
        string method = "item/completed", string extra = "", bool rpc = false)
    {
        var identifier = rpc ? "\"id\":11," : "";
        using var doc = JsonDocument.Parse($$"""
            { {{identifier}}"method":"{{method}}","params":{"threadId":"thread","turnId":"turn",
              "item":{"id":"{{id}}","type":"{{kind}}","path":{{JsonSerializer.Serialize(path)}}{{extra}} } } }
            """);
        return doc.RootElement.Clone();
    }
}
