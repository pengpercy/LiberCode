using System.Text.Json;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeToolItemProjectionTests
{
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
