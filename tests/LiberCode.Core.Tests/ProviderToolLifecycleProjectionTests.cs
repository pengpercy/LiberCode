using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderToolLifecycleProjectionTests
{
    [Theory]
    [InlineData("item.started", "failed", 11, false)]
    [InlineData("item.completed", "completed", 0, false)]
    [InlineData("item.completed", "completed", 2, true)]
    [InlineData("item.completed", "failed", 0, true)]
    public void CodexUsesOnlyTheTerminalProviderResult(string type, string status, int exit, bool failed)
    {
        var item = CodexCliDriver.ParseCodexJsonlLine($$"""
            {"type":"{{type}}","item":{"type":"command_execution","id":"tool-a","command":"true","status":"{{status}}","exit_code":{{exit}} } }
            """);
        Assert.NotNull(item);
        Assert.Equal("tool-a", item.ActivityId);
        Assert.Equal(failed, item.ToolFailed);
    }

    [Theory]
    [InlineData("completed", false)]
    [InlineData("failed", true)]
    public void AcpRecognizesTerminalToolFailuresWithoutFailingTheTurn(string status, bool failed)
    {
        var item = AcpClientDriver.ParseAcpNotificationLine($$"""
            {"method":"session/update","params":{"sessionId":"test","update":{"sessionUpdate":"tool_call_update","toolCallId":"tool-a","status":"{{status}}" } } }
            """);
        Assert.NotNull(item);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, item.Kind);
        Assert.Equal("tool-a", item.ActivityId);
        Assert.Equal(failed, item.ToolFailed);
    }

    [Fact]
    public void CodexTerminalReasoningIsAnAuthoritativeSummarySnapshot()
    {
        var item = CodexCliDriver.ParseCodexJsonlLine("""
            {"type":"item.completed","item":{"type":"reasoning","id":"summary-a","text":"visible summary"}}
            """);
        Assert.NotNull(item);
        Assert.Equal(ProviderStreamEventKind.ReasoningDelta, item.Kind);
        Assert.True(item.ReplacesMessage);
    }
}
