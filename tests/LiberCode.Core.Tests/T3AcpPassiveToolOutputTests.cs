using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpPassiveToolOutputTests
{
    [Theory]
    [InlineData("completed", false)]
    [InlineData("failed", true)]
    public void TerminalCommandRetainsBoundedDisplayTailOnly(string status, bool failed)
    {
        var output = string.Join('\n', Enumerable.Range(0, 2_000)
            .Select(i => $"fixture {i:D4}: {new string('x', 45)}é"));
        var eventItem = Assert.IsType<ProviderStreamEvent>(Read("execute", status, "fixture", output));
        var tail = Assert.IsType<string>(eventItem.Detail);
        Assert.Equal(ActivityKind.Command, eventItem.Activity);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, eventItem.Kind);
        Assert.Equal("fixture", eventItem.ActivityId);
        Assert.Equal(failed, eventItem.ToolFailed);
        Assert.StartsWith(TimelineToolOutput.TruncationMarker, tail, StringComparison.Ordinal);
        Assert.EndsWith(output[^100..], tail, StringComparison.Ordinal);
        Assert.InRange(tail.Length, 1, AcpPassiveToolOutput.MaximumTailCharacters);
        Assert.DoesNotContain("fixture 0000", tail, StringComparison.Ordinal);
        Assert.DoesNotContain("ignored-opaque-field", tail, StringComparison.Ordinal);
    }

    [Fact]
    public void OtherKindsAndNonterminalOrUnkeyedUpdatesDoNotAcquireCommandOutput()
    {
        Assert.Null(Read("execute", "in_progress", "fixture", "visible only at completion"));
        Assert.Null(Read("other", "completed", "fixture", "not a command")?.Detail);
        Assert.Null(Read("execute", "cancelled", "fixture", "not successful output")?.Detail);
        Assert.Null(Read("execute", "completed", null, "missing correlation")?.Detail);
    }

    private static ProviderStreamEvent? Read(string kind, string status, string? id, string text) =>
        AcpClientDriver.ParseAcpNotificationLine(JsonSerializer.Serialize(new
        {
            method = "session/update",
            @params = new { sessionId = "fixture-session", update = new
            {
                sessionUpdate = "tool_call_update", toolCallId = id, kind, status,
                rawInput = "ignored-opaque-field", rawOutput = "ignored-opaque-field",
                content = new object[]
                {
                    new { type = "content", content = new { type = "text", text } },
                    new { type = "content", content = new { type = "image", data = "ignored-opaque-field" } },
                },
            } },
        }));
}
