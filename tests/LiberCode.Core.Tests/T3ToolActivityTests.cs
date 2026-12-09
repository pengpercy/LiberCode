using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ToolActivityTests
{
    // T3 15a3ce8 packages/shared/src/toolActivity.test.ts:6.
    [Theory]
    [InlineData("read", null, "", ActivityKind.ReadOrSearch)]
    [InlineData(null, "Grep", "", ActivityKind.Search)]
    [InlineData(null, "Read", "", ActivityKind.ReadOrSearch)]
    [InlineData(null, "github.read_file", "", ActivityKind.Tool)]
    [InlineData(null, "mongodb.find", "", ActivityKind.Tool)]
    [InlineData(null, "mcp__github__read_file", "", ActivityKind.Tool)]
    [InlineData(null, null, "Find", ActivityKind.Tool)]
    public void AcpDisplayUsesStructuredKindAndToolNameWithoutSniffingTitles(
        string? kind, string? name, string title, ActivityKind expected)
    {
        var frame = JsonSerializer.Serialize(new
        {
            method = "session/update",
            @params = new { update = new { sessionUpdate = "tool_call", title, toolCallId = "tool-a", kind, toolName = name } },
        });
        var evt = Assert.IsType<ProviderStreamEvent>(AcpClientDriver.ParseAcpNotificationLine(frame));
        Assert.Equal(ProviderStreamEventKind.ToolCallStarted, evt.Kind);
        Assert.Equal("tool-a", evt.ActivityId);
        Assert.Equal(expected, evt.Activity);
        Assert.Equal(title, evt.Text);
        Assert.Null(evt.ChangedFiles);
        Assert.Null(evt.Approval);
    }

    [Fact]
    public void AcpSearchKeepsOnlyBoundedPathOnEmptyUpdateAndNonemptyReplacementClearsMissingFields()
    {
        var input = new AcpClientDriver.AcpToolSearchInput();
        Parse("tool_call", "pending", "keep", new { path = "src/a.ts" });
        Parse("tool_call_update", "in_progress", "keep", new { });
        Assert.Null(Parse("tool_call_update", "completed", "other", new { })?.Detail);
        var result = Assert.IsType<ProviderStreamEvent>(Parse("tool_call_update", "completed", "keep", new { }));
        Assert.Equal("one.ts\n  2: fixture", result.Detail);
        Assert.Null(result.ChangedFiles);
        Assert.Null(Parse("tool_call_update", "completed", "keep", new { })?.Detail);

        Parse("tool_call", "pending", "replace", new { path = "src/a.ts" });
        Parse("tool_call_update", "in_progress", "replace", new { startLine = 4 });
        Assert.Null(Parse("tool_call_update", "completed", "replace", new { })?.Detail);

        Parse("tool_call", "pending", "clear", new { path = "src/a.ts" });
        Assert.Null(Parse("tool_call_update", "completed", "clear", null)?.Detail);
        Parse("tool_call", "pending", "remote", new { path = "https://example.invalid/file" });
        Assert.Null(Parse("tool_call_update", "completed", "remote", new { })?.Detail);

        ProviderStreamEvent? Parse(string sessionUpdate, string status, string toolCallId, object? rawInput) =>
            AcpClientDriver.ParseAcpNotificationLine(JsonSerializer.Serialize(new
            {
                method = "session/update",
                @params = new { update = new { sessionUpdate, status, toolCallId, rawInput, kind = "search", title = "grep", rawOutput = "one.ts:2:fixture" } },
            }), input);
    }

    // A native timeline row only retains bounded display metadata, not arbitrary rawInput.
    // This verifies the portable same-ID retention/replacement portion of upstream :16.
    [Fact]
    public void SameIdKeepsExistingDisplayMetadataOnEmptyUpdateAndReplacesOnNonemptyUpdate()
    {
        var projection = new ToolActivityProjection();
        var rows = new List<TurnActivityItem>();
        var initial = new TurnActivityItem("row", ActivityKind.ReadOrSearch, "Read", "src/a.ts", "first");
        var other = initial with { Id = "other", Detail = "src/b.ts" };
        Assert.True(projection.Apply(rows, initial, "native-a", null, completed: false));
        Assert.True(projection.Apply(rows, other, "native-b", null, completed: false));
        Assert.False(projection.Apply(rows, initial with { Detail = "" }, "native-a", null, completed: false));
        Assert.Equal("src/a.ts", rows[0].Detail);
        Assert.True(projection.Apply(rows, initial with { Detail = "startLine: 4" }, "native-a", null, completed: false));
        Assert.Equal("startLine: 4", rows[0].Detail);
        Assert.Equal("src/b.ts", rows[1].Detail);
        Assert.Equal("first", rows[0].Timestamp);
    }
}
