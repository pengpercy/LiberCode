using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpPassiveRuntimeProjectionTests
{
    [Fact]
    public void EmptyTextKeepaliveDoesNotProduceContentButWhitespaceSurvives()
    {
        Assert.Null(Parse(new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "" } }));
        var whitespace = Assert.IsType<ProviderStreamEvent>(Parse(
            new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = " " } }));
        Assert.Equal(ProviderStreamEventKind.TextDelta, whitespace.Kind);
        Assert.Equal(" ", whitespace.Text);
    }

    [Fact]
    public void CancelledToolTerminatesTheSameActivityWithoutEndingTheProviderTurn()
    {
        var started = Assert.IsType<ProviderStreamEvent>(Parse(new
        {
            sessionUpdate = "tool_call", status = "in_progress", toolCallId = "fixture-tool", kind = "execute", title = "Fixture",
        }));
        var cancelled = Assert.IsType<ProviderStreamEvent>(Parse(new
        {
            sessionUpdate = "tool_call_update", status = "cancelled", toolCallId = "fixture-tool",
        }));
        Assert.Equal(ProviderStreamEventKind.ToolCallStarted, started.Kind);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, cancelled.Kind);
        Assert.True(cancelled.ToolFailed);
        Assert.Equal(started.ActivityId, cancelled.ActivityId);
        var next = Assert.IsType<ProviderStreamEvent>(Parse(
            new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "Follow-up content" } }));
        Assert.Equal(ProviderStreamEventKind.TextDelta, next.Kind);
        Assert.Equal("Follow-up content", next.Text);
    }

    private static ProviderStreamEvent? Parse(object update) => AcpClientDriver.ParseAcpNotificationLine(
        JsonSerializer.Serialize(new { method = "session/update", @params = new { sessionId = "fixture-session", update } }));
}
