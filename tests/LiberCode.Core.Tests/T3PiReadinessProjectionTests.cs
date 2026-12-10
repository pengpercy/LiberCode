using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PiReadinessProjectionTests
{
    [Theory] // Frozen packages/provider-pi/src/server/status.test.ts:266.
    [InlineData("example", "missing", true)]
    [InlineData("vendor", "uncatalogued-model", false)]
    [InlineData("router", "auto", false)]
    [InlineData("", "unknown", false)]
    public void OnlyPlausibleActiveModelsOutsideDiscoveredProvidersNeedTheExtraDiagnostic(
        string provider, string modelId, bool expected)
    {
        ModelDescriptor[] catalog =
        [
            new("vendor/catalogued-model", "Catalogued Model", ProviderDriverKind.Pi, [], "", SubProvider: "vendor"),
            new("router/auto", "Auto", ProviderDriverKind.Pi, [], "", SubProvider: "router")
        ];
        Assert.Equal(expected, ProviderSetup.PiNeedsDefaultModelDiagnostic(provider, modelId, catalog));
    }

    [Fact]
    public void OnlyAnExplicitCredentialFailureGetsTheCredentialSpecificMessage()
    {
        const string missingCredentials = "Pi 默认模型（{0}）未配置 {1} 的凭据。";
        const string missingInventory = "Pi 默认模型（{0}）使用 {1}，但 Pi 中没有该提供方的可用模型。";
        Assert.StartsWith(missingCredentials, ProviderSetup.PiDefaultModelDiagnostic("credentials_not_configured"));
        Assert.StartsWith(missingInventory, ProviderSetup.PiDefaultModelDiagnostic("provider_not_found"));
        Assert.StartsWith(missingInventory, ProviderSetup.PiDefaultModelDiagnostic(null));
    }
}
