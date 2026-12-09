using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpBinaryPreviewProjectionTests
{
    [Fact]
    public void BinaryContentOnlyProjectsBoundedFixedPlaceholders()
    {
        var state = new AcpClientDriver.PreviewMessages();
        const string binary = "unused-fixture-body";
        const string uri = "data:application/octet-stream;base64,unused-fixture-body";
        using var message = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            sessionUpdate = "agent_message", messageId = "fixture",
            content = new object[]
            {
                new { type = "text", text = "Before " },
                new { type = "image", data = binary, mimeType = "image/png", uri },
                new { type = "audio", data = binary, mimeType = "audio/wav" },
                new { type = "resource", resource = new { blob = binary, mimeType = "application/octet-stream", uri } },
                new { type = "image", data = binary, mimeType = binary, uri },
            },
        }));
        Assert.True(state.Apply(message.RootElement, out var projection));
        var reply = Assert.IsType<ProviderStreamEvent>(projection);
        Assert.Equal("fixture", reply.MessageId);
        Assert.True(reply.ReplacesMessage);
        Assert.Equal("Before [ACP image (image/png)][ACP audio (audio/wav)][ACP binary resource][ACP image]", reply.Text);
        Assert.DoesNotContain(binary, reply.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("data:", reply.Text, StringComparison.Ordinal);
        Assert.Empty(state.ReasoningEvents());
    }
}
