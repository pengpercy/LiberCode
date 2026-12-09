using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ClaudeGatewayOptionLabelTests
{
    [Theory]
    [InlineData("max")]
    [InlineData("")]
    public void OpaqueGatewayModelAndItsExplicitEffortAreNotRemapped(string effort)
    {
        var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "gateway-route", effort,
            ContextWindow: "1m");

        Assert.Equal("gateway-route", ProviderSetup.ClaudeWireModel(selection));
        Assert.Equal(effort, ProviderSetup.ClaudeWireEffort(effort, selection.ModelId));
    }
}
