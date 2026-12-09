using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ClaudeChildModelMetadataTests
{
    [Theory]
    [InlineData("fixture-child-model", "fixture-child-model")]
    [InlineData(null, null)]
    [InlineData(" ", null)]
    public void NativeChildFrameKeepsOnlyItsOwnExplicitModel(string? reportedModel, string? expected)
    {
        var line = JsonSerializer.Serialize(new
        {
            type = "system", subtype = "task_progress", task_id = "fixture-child", status = "running",
            model = reportedModel, summary = "Synthetic child progress.",
        });

        var projected = Assert.Single(ProviderOrchestrationEvents.ParseClaude(line));
        var child = Assert.IsType<ProviderSubagentUpdate>(projected.Subagent);
        Assert.Equal("fixture-child", child.Id);
        Assert.Equal(expected, child.Model);
        Assert.Equal(ThreadStatus.Running, child.Status);
        Assert.Equal("Synthetic child progress.", child.Detail);
        Assert.False(child.IsStart);
    }
}
