using System.Text.Json;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpMessageIdentityProjectionTests
{
    [Fact]
    public void InterleavedExistingMessageIdsRetainDistinctProgressAndFinalText()
    {
        var projection = new KeyedReplyProjection();
        foreach (var (messageId, text) in new[] { ("one", "First"), ("two", "Final"), ("one", " update") })
        {
            var item = Assert.IsType<ProviderStreamEvent>(Parse(messageId, text));
            Assert.Equal(ProviderStreamEventKind.TextDelta, item.Kind);
            Assert.Equal(messageId, item.MessageId);
            projection.Apply(item.MessageId!, item.Text, item.ReplacesMessage, 0, "fixture", out _);
        }
        Assert.Equal("First update", Assert.Single(projection.Progress).Markdown);
        Assert.Equal("Final", projection.FinalText);
    }

    [Fact]
    public void OptionalMalformedOrOverlongIdentityFallsBackToPlainText()
    {
        foreach (var invalid in new object?[] { null, 4, "", new string('a', 513) })
        {
            var item = Assert.IsType<ProviderStreamEvent>(Parse(invalid, "Existing content"));
            Assert.Null(item.MessageId);
            Assert.Equal("Existing content", item.Text);
        }
    }

    private static ProviderStreamEvent? Parse(object? id, string text) =>
        AcpClientDriver.ParseAcpNotificationLine(JsonSerializer.Serialize(new
        {
            method = "session/update",
            @params = new { sessionId = "fixture", update = new
            {
                sessionUpdate = "agent_message_chunk", messageId = id, content = new { type = "text", text },
            } },
        }));
}
