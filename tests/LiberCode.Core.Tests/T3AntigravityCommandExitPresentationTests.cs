using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AntigravityCommandExitPresentationTests
{
    [Fact]
    public void TypedAntigravityExitCodeCanAccompanyThePassiveTerminalOutput()
    {
        const string json = """
            {"method":"session/update","params":{"update":{"sessionUpdate":"tool_call_update","kind":"execute",
            "status":"completed","toolCallId":"terminal-fixture","title":"fixture command",
            "rawOutput":{"exit_code":3,"internal":"ignore private raw terminal metadata"},
            "content":[{"type":"content","content":{"type":"text","text":"hello from passive terminal"}}]}}}
            """;
        var activity = Assert.IsType<ProviderStreamEvent>(
            AcpClientDriver.ParseAcpNotificationLine(json, searchInput: null, driver: ProviderDriverKind.Antigravity));
        var numeric = typeof(ProviderStreamEvent).GetProperty("CommandExitCode")?.GetValue(activity);
        Assert.True(numeric is 3 && activity.ToolFailed && activity.Detail == "hello from passive terminal",
            "Passive ACP command output retains the trusted numeric exit code without exposing raw output.");
        var unrelated = Assert.IsType<ProviderStreamEvent>(
            AcpClientDriver.ParseAcpNotificationLine(json, searchInput: null, driver: ProviderDriverKind.OpenCode));
        Assert.Null(typeof(ProviderStreamEvent).GetProperty("CommandExitCode")?.GetValue(unrelated));
        Assert.False(unrelated.ToolFailed);

        var rows = new List<TurnActivityItem>();
        var projection = new LiberCode.Core.Orchestration.ToolActivityProjection();
        var running = new TurnActivityItem("started", ActivityKind.Command, "fixture command", "", "offline",
            Lifecycle: TurnActivityLifecycle.Running);
        projection.Apply(rows, running, activity.ActivityId, null, completed: false);
        var completed = new TurnActivityItem("completed", ActivityKind.Command, "fixture command", "", "offline",
            CommandOutput: activity.Detail, Lifecycle: TurnActivityLifecycle.Failed);
        typeof(TurnActivityItem).GetProperty("CommandExitCode")!.SetValue(completed, numeric);
        Assert.True(projection.Apply(rows, completed, activity.ActivityId, null, completed: true));
        Assert.False(projection.Apply(rows, running, activity.ActivityId, null, completed: false));
        var persisted = Assert.Single(rows);
        Assert.Equal("started", persisted.Id);
        Assert.Equal("hello from passive terminal", persisted.CommandOutput);
        Assert.Equal(3, typeof(TurnActivityItem).GetProperty("CommandExitCode")?.GetValue(persisted));
    }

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
