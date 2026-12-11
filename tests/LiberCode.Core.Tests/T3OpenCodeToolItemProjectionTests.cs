using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeToolItemProjectionTests
{
    [Theory]
    [InlineData("shell", "completed", "1", 1, true)]
    [InlineData("bash", "completed", "0", 0, false)]
    [InlineData("powershell", "error", "-7", -7, true)]
    [InlineData("bash", "running", "9", null, false)]
    [InlineData("bash", "completed", "\"1\"", null, false)]
    [InlineData("read", "completed", "9", null, false)]
    public void OnlyAnOwnedTerminalShellExitStatusAffectsTheToolOutcome(string tool, string status, string wireExit,
        int? expectedExit, bool failed)
    {
        using var part = JsonDocument.Parse($$"""
            {"id":"fixture-item","type":"tool","tool":"{{tool}}","state":{
              "status":"{{status}}","title":"Display-only task",
              "metadata":{"exit":{{wireExit}} },"output":"opaque fixture output"} }
            """);
        var projected = OpenCodeServerTurn.ProjectToolActivity(part.RootElement);
        Assert.True(projected.CommandExitCode == expectedExit && projected.ToolFailed == failed,
            "OpenCode shell tool items must reflect typed terminal exit metadata without using their output.");
        Assert.Equal(status == "running" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted,
            projected.Kind);
        Assert.Equal("fixture-item", projected.ActivityId);
        Assert.Null(projected.Detail);
        if (tool != "read") Assert.Equal(ActivityKind.Command, projected.Activity);
    }

    // Frozen toolItems.test.ts:123: provider envelope with captured 2.4.1 grouping.
    [Fact]
    public void CapturedOpenCodeGrepResultProjectsBothMatchesAsPlainTimelineText()
    {
        using var part = JsonDocument.Parse("""
            {
              "id":"grep-item", "type":"tool", "tool":"grep",
              "state":{
                "status":"completed",
                "input":{"pattern":"export const \\w+","path":"/repo/src"},
                "output":"Found 2 matches\n/repo/src/one.ts:\n  Line 1: export const heading = \"intro\";\n\n\n/repo/src/two.ts:\n  Line 1: export const second = 2;"
              }
            }
            """);
        var projected = OpenCodeServerTurn.ProjectToolActivity(part.RootElement);

        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, projected.Kind);
        Assert.Equal("grep-item", projected.ActivityId);
        Assert.Equal("/repo/src/one.ts\n  1: export const heading = \"intro\";\n\n/repo/src/two.ts\n  1: export const second = 2;", projected.Detail);
        Assert.Null(projected.ChangedFiles);
    }
}
