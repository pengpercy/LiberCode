using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AntigravityCommandExitPresentationTests
{
    [Theory]
    [InlineData("execute", "completed", "synthetic-call", "1", ProviderDriverKind.Antigravity, true)]
    [InlineData("execute", "completed", "synthetic-call", "0", ProviderDriverKind.Antigravity, false)]
    [InlineData("execute", "completed", "synthetic-call", "\"1\"", ProviderDriverKind.Antigravity, false)]
    [InlineData("execute", "completed", "synthetic-call", "1.5", ProviderDriverKind.Antigravity, false)]
    [InlineData("execute", "completed", "synthetic-call", "null", ProviderDriverKind.Antigravity, false)]
    [InlineData("execute", "completed", "", "1", ProviderDriverKind.Antigravity, false)]
    [InlineData("read", "completed", "synthetic-call", "1", ProviderDriverKind.Antigravity, false)]
    [InlineData("execute", "completed", "synthetic-call", "1", ProviderDriverKind.OpenCode, false)]
    [InlineData("read", "failed", "synthetic-call", "0", ProviderDriverKind.Antigravity, true)]
    public void OnlyAnAntigravityExecuteCompletionCanInferFailureFromItsExitCode(
        string kind, string status, string id, string exit, ProviderDriverKind driver, bool failed)
    {
        using var number = JsonDocument.Parse(exit);
        var update = new
        {
            sessionUpdate = "tool_call_update", kind, status, toolCallId = id,
            rawOutput = new { exit_code = number.RootElement, output = "Untrusted raw output" }
        };
        var line = JsonSerializer.Serialize(new { method = "session/update", @params = new { update } });
        var projected = Assert.IsType<ProviderStreamEvent>(
            AcpClientDriver.ParseAcpNotificationLine(line, searchInput: null, driver: driver));
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, projected.Kind);
        Assert.Equal(id, projected.ActivityId);
        Assert.Equal(failed, projected.ToolFailed);
        Assert.Null(projected.Detail);
    }
}
