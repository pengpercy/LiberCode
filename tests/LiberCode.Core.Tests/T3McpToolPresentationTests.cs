using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3McpToolPresentationTests
{
    [Theory]
    [InlineData("orchestrator_capabilities", "Get orchestration capabilities")]
    [InlineData("delegate_task", "Delegate a child task")]
    [InlineData("task_status", "Get delegated task status")]
    [InlineData("task_cancel", "Cancel a delegated task")]
    [InlineData("lc_thread_list", "List conversations")]
    [InlineData("lc_thread_read", "Read a conversation")]
    [InlineData("t3_thread_list", "List conversations")]
    [InlineData("t3_thread_read", "Read a conversation")]
    [InlineData("t3_thread_send", "Send to a conversation")]
    [InlineData("t3_thread_wait", "Wait for a conversation")]
    public void ScopedNativeToolUsesStableLabelWithoutReplacingRawIdentity(string tool, string label)
    {
        var started = Project("item/started", "libercode", tool);
        var completed = Project("item/completed", "libercode", tool);
        Assert.Equal(ProviderStreamEventKind.ToolCallStarted, started.Kind);
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, completed.Kind);
        foreach (var evt in new[] { started, completed })
        {
            Assert.Equal(label, evt.ToolDisplayName);
            Assert.Equal(tool, evt.ToolName);
            Assert.Equal(tool, evt.Text);
            Assert.Equal("fixture-id", evt.ActivityId);
            Assert.Null(evt.Approval);
        }
    }

    [Theory]
    [InlineData("another-server", "delegate_task")]
    [InlineData("t3-code", "delegate_task")]
    [InlineData("LIBERCODE", "delegate_task")]
    [InlineData(null, "delegate_task")]
    [InlineData("libercode", "mcp__another-server__delegate_task")]
    [InlineData("libercode", "t3_queue")]
    [InlineData("libercode", "t3_thread_transfer")]
    [InlineData("libercode", "t3_thread_configure")]
    [InlineData("libercode", "schedule_task")]
    public void ForeignOrUnavailableToolKeepsItsOrdinaryTitle(string? server, string tool)
    {
        var evt = Project("item/completed", server, tool);
        Assert.Null(evt.ToolDisplayName);
        Assert.Equal(tool, evt.ToolName);
        Assert.Equal(tool, evt.Text);
    }

    private static ProviderStreamEvent Project(string method, string? server, string tool) =>
        Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification(method,
            JsonSerializer.SerializeToElement(new
            {
                item = new
                {
                    type = "mcpToolCall", id = "fixture-id", server, tool,
                    arguments = new { task = "synthetic", action = "list", scheduledTaskId = "fixture-schedule" },
                },
            }), []));
}
