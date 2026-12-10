using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpPreviewCompactionProjectionTests
{
    [Theory]
    [InlineData("completed", false)]
    [InlineData("failed", true)]
    public void OwnedPassiveLifecycleProducesOneCorrelatedStatusWithoutPublishingPayload(string status, bool failed)
    {
        var state = new AcpClientDriver.PreviewMessages();
        var start = Assert.IsType<ProviderStreamEvent>(Update(state, "fixture-1", "in_progress"));
        Assert.Equal(ProviderStreamEventKind.ToolCallStarted, start.Kind);
        Assert.Equal(ActivityKind.Tool, start.Activity);
        Assert.Equal("Compact context", start.Text);
        Assert.Null(Update(state, "fixture-1", "in_progress"));
        var end = Assert.IsType<ProviderStreamEvent>(Update(state, "fixture-1", status));
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, end.Kind);
        Assert.Equal("acp-compaction:fixture-1", end.ActivityId);
        Assert.Equal(start.ActivityId, end.ActivityId);
        Assert.Equal(start.Text, end.Text);
        Assert.Equal(failed, end.ToolFailed);
        Assert.Null(end.Detail);
        Assert.Null(Update(state, "fixture-1", "in_progress"));
        Assert.Null(Update(state, "fixture-1", status));
        Assert.Null(Update(state, "", status));
        Assert.Null(Update(state, new string('a', 257), status));
        Assert.Null(Update(state, "fixture-2", "idle"));
    }

    private static ProviderStreamEvent? Update(AcpClientDriver.PreviewMessages state, string id, string status)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            sessionUpdate = "compaction_update", compactionId = id, status,
            summary = new[] { new { type = "text", text = "Do not publish this summary" } },
            error = "Do not publish this transport diagnostic",
        }));
        Assert.True(state.Apply(document.RootElement, out var display));
        return display;
    }
}
