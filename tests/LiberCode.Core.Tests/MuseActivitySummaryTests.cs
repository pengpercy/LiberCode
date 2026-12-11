using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MuseActivitySummaryTests
{
    [Theory]
    [InlineData("""{"kind":"toolCall","tool":"list_files","status":"completed","summary":["First result","","Second result"]}""", "First result\n\nSecond result")]
    [InlineData("""{"kind":"toolCall","tool":"list_files","status":"completed","summary":["Current summary"],"finalSummary":"Later fallback"}""", "Current summary")]
    [InlineData("""{"kind":"toolCall","tool":"list_files","status":"completed","text":"Direct text","summary":["Summary"]}""", "Direct text")]
    [InlineData("""{"kind":"toolCall","tool":"list_files","status":"completed","visibleOutput":"","summary":["Summary"]}""", "")]
    [InlineData("""{"kind":"toolCall","tool":"list_files","status":"completed","summary":[],"finalSummary":"Not used when summary is present"}""", "")]
    [InlineData("""{"kind":"toolCall","tool":"list_files","status":"completed","summary":["Do not use partial data",{"text":"Not a string"}],"finalSummary":"Fallback"}""", "Fallback")]
    public void ProjectsOnlyTypedSummaryInProviderOutputOrder(string frame, string expected)
    {
        using var document = JsonDocument.Parse(frame);
        var activity = Assert.IsType<ProviderStreamEvent>(ProviderSetup.PresentMuseItem(document.RootElement, "fixture-item"));
        Assert.Equal(ProviderStreamEventKind.ToolCallCompleted, activity.Kind);
        Assert.Equal("fixture-item", activity.ActivityId);
        Assert.Equal(ActivityKind.Tool, activity.Activity);
        Assert.False(activity.ToolFailed);
        Assert.Equal(expected, activity.Detail);
    }
}
