using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3McpForeignLogoBoundaryTests
{
    // Frozen mcpToolPresentation.test.ts:5, native projection only.
    [Fact]
    public void ForeignMcpLogoAndTitleCannotReplaceThePlainToolPresentation()
    {
        var ordinary = Project(null, null);
        var decorated = Project("javascript:alert(1)", new string('x', 161));
        Assert.Equal(ordinary, decorated);
        Assert.Equal("get_weather", decorated.ToolName);
        Assert.Equal("get_weather", decorated.Text);
        Assert.Null(decorated.ToolDisplayName);
        Assert.Equal(ActivityKind.Tool, ToolActivityProjection.Classify(decorated.ToolName));

        static ProviderStreamEvent Project(string? iconUrl, string? title) =>
            Assert.IsType<ProviderStreamEvent>(CodexCliDriver.ProjectNotification(
                "item/completed", JsonSerializer.SerializeToElement(new
                {
                    item = new { type = "mcpToolCall", id = "inert-fixture", server = "weather", tool = "get_weather", iconUrl, title }
                }), []));
    }
}
