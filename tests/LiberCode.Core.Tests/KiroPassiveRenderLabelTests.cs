using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class KiroPassiveRenderLabelTests
{
    [Theory]
    [InlineData(ProviderDriverKind.Kiro, "t3-code", "t3-code::html_render", true)]
    [InlineData(ProviderDriverKind.Kiro, "other", "t3-code::html_render", false)]
    [InlineData(ProviderDriverKind.Kiro, "t3-code", "other::html_render", false)]
    [InlineData(ProviderDriverKind.AcpRegistry, "t3-code", "t3-code::html_render", false)]
    public void UsesCanonicalLabelOnlyForExactKiroToolProvenance(ProviderDriverKind driver, string server, string id, bool canonical)
    {
        foreach (var phase in new[] { "tool_call", "tool_call_update" })
        {
            var frame = $$$"""
                {"method":"session/update","params":{"sessionId":"synthetic","update":{
                    "sessionUpdate":"{{{phase}}}","toolCallId":"fixture-item","title":"@t3-code/html_render",
                    "kind":"other","status":"completed","rawInput":{"tool_id":"{{{id}}}","arguments":{"html":"inert fixture markup"}},
                    "_meta":{"kiro":{"serverName":"{{{server}}}","toolOrigin":"default"} }
                }} }
                """;
            var activity = Assert.IsType<ProviderStreamEvent>(AcpClientDriver.ParseAcpNotificationLine(frame, searchInput: null, driver: driver));
            Assert.Equal(phase == "tool_call" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted, activity.Kind);
            Assert.Equal("fixture-item", activity.ActivityId);
            Assert.False(activity.ToolFailed);
            Assert.Null(activity.Detail);
            Assert.Equal(canonical ? "t3-code.html_render" : "@t3-code/html_render", activity.Text);
            if (canonical) Assert.Equal("t3-code.html_render", activity.ToolName);
        }
    }
}
