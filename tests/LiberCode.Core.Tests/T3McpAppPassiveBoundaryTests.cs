using System.Text;
using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3McpAppPassiveBoundaryTests
{
    [Fact]
    public void StoredAndCompactAppMetadataRemainInertAcrossRealNotificationProjection()
    {
        var app = new
        {
            attachmentId = "fictional-unlinked-result",
            server = "fixture",
            tool = "show_card",
            resourceUri = "ui://fixture/card",
            csp = new { connectDomains = new[] { "https://fixture.invalid", "*" }, resourceDomains = new[] { "https://assets.invalid" } },
        };
        foreach (var payload in new[]
        {
            JsonSerializer.SerializeToElement(new { t3McpApp = app, result = new { content = Array.Empty<string>() } }),
            JsonSerializer.SerializeToElement(new { t3McpApp = app }),
            JsonSerializer.SerializeToElement(new
            {
                t3McpApp = app, structuredContent = new { threadId = "verified-thread" },
            }),
        })
        {
            var result = Project(payload);
            Assert.Null(result.Image);
            Assert.Null(result.Approval);
            Assert.Null(result.ChangedFiles);
            Assert.Null(result.NativeFileChange);
            Assert.Equal(payload.TryGetProperty("structuredContent", out _) ? "threadId: verified-thread" : null, result.Detail);
            Assert.DoesNotContain(app.resourceUri, result.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("https://fixture.invalid", result.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("resource")]
    [InlineData("resource_link")]
    [InlineData("image")]
    [InlineData("app")]
    public void ExplicitlyNonTextBlocksCannotStandInForTheExistingScopedTextResult(string type)
    {
        var entry = new { type, text = """{"threadId":"not-a-text-result"}""" };
        var safe = new { type = "text", text = """{"messageId":"verified-message"}""" };
        var mixed = Project(JsonSerializer.SerializeToElement(new { content = new[] { entry, safe } }));
        Assert.Equal("messageId: verified-message", mixed.Detail);
        var passive = Project(JsonSerializer.SerializeToElement(new { content = new[] { entry }, isError = true }));
        Assert.Null(passive.Detail);
        Assert.Null(passive.Image);
        Assert.Null(passive.Approval);
        Assert.True(passive.ToolFailed);
    }

    [Fact]
    public void LargeAppMetadataAndWrongToolNeverExpandNativeDisplay()
    {
        const string id = "known-thread";
        var domains = Enumerable.Range(0, 32).Select(index => $"https://{new string('a', 200)}{index}.invalid").ToArray();
        var payload = JsonSerializer.SerializeToElement(new
        {
            t3McpApp = new { attachmentId = "passive-reference", server = "fixture",
                tool = "show_card", resourceUri = "ui://fixture/card",
                csp = new { connectDomains = domains, resourceDomains = domains } },
            structuredContent = new { threadId = id },
        });
        var projected = Project(payload);
        Assert.Equal("threadId: known-thread", projected.Detail);
        Assert.InRange(Encoding.UTF8.GetByteCount(projected.Detail!), 1, 256);
        Assert.Null(Project(payload, "other", "t3_thread_send").Detail);
        Assert.Null(Project(payload, "libercode", "show_card").Detail);
        Assert.Null(projected.Image);
        Assert.Null(projected.Approval);
    }

    private static ProviderStreamEvent Project(JsonElement result, string server = "libercode", string tool = "t3_thread_send") =>
        Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification("item/completed",
            JsonSerializer.SerializeToElement(new { item = new { type = "mcpToolCall", id = "fixture", server, tool, result } }), []));
}
