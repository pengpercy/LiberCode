using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpOrdinaryToolIdentityTests
{
    [Fact]
    public void OrdinaryExecuteRetainsNativeActivityWithoutMcpDecoration()
    {
        var frame = JsonSerializer.Serialize(new
        {
            method = "session/update",
            @params = new
            {
                sessionId = "fixture",
                update = new
                {
                    sessionUpdate = "tool_call", toolCallId = "exec-2", kind = "execute",
                    title = "cat package.json", status = "in_progress",
                    rawInput = new { command = "cat package.json" }
                }
            }
        });
        var projected = Assert.IsType<ProviderStreamEvent>(AcpClientDriver.ParseAcpNotificationLine(frame));
        Assert.Equal(ProviderStreamEventKind.ToolCallStarted, projected.Kind);
        Assert.Equal("exec-2", projected.ActivityId);
        Assert.Equal("cat package.json", projected.ToolName);
        Assert.Null(projected.ToolDisplayName);
    }
}
