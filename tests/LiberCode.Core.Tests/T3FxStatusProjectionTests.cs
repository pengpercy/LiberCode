using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3FxStatusProjectionTests
{
    [Fact]
    public void SignedOutDefaultLeavesSignedInBackendSelectable()
    {
        using var status = JsonDocument.Parse("""{"auth":"missing","model":"spacexai/grok-4.7"}""");
        var projected = ProviderSetup.ProjectFxStatus(status.RootElement,
            [("gateway", "Vercel AI Gateway", false, null), ("codex", "Codex subscription", true, new[] { "gpt-5.5" }),
                ("grok", "Grok subscription", false, null)], "0.0.14");

        Assert.Equal(ProviderHealth.Ready, projected.Health);
        Assert.Equal("0.0.14", projected.Version);
        Assert.Equal(new[] { "default", "codex:gpt-5.5" }, projected.Models.Select(model => model.Id));
        Assert.Equal("Codex subscription", projected.Models[1].SubProvider);
        Assert.Equal(new[] { "Vercel AI Gateway" }, projected.DetailValues);
    }

    [Theory]
    [InlineData("{\"auth\":\"missing\"}", ProviderHealth.SignedOut)]
    [InlineData("{}", ProviderHealth.Unverified)]
    public void DistinguishesSignedOutFromUnknownStatus(string json, ProviderHealth expected)
    {
        using var status = JsonDocument.Parse(json);
        var projected = ProviderSetup.ProjectFxStatus(status.RootElement,
            [("gateway", "Vercel AI Gateway", false, null), ("codex", "Codex subscription", false, null),
                ("grok", "Grok subscription", false, null)], "0.0.14");

        Assert.Equal(expected, projected.Health);
        Assert.Empty(projected.Models);
    }
}
