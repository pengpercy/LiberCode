using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AcpV1ModelPreflightTests
{
    [Theory]
    [InlineData("{}", "model", false, true, null)]
    [InlineData("{}", "model", true, false, null)]
    [InlineData("{}", "default", true, true, null)]
    [InlineData("""{"models":{"currentModelId":"model"}}""", "model", true, true, null)]
    [InlineData("""{"models":{"currentModelId":"other","availableModels":[{"modelId":"model"}]}}""", "model", true, true, "session/set_model")]
    [InlineData("""{"models":{"currentModelId":"other","availableModels":[{"modelId":"other"}]}}""", "model", false, false, null)]
    [InlineData("""{"models":{"currentModelId":"other","availableModels":[]}}""", "model", false, false, null)]
    [InlineData("""{"configOptions":[{"category":"model","id":"pick","currentValue":"other","options":[{"options":[{"value":"model"}]}]}]}""", "model", true, true, "session/set_config_option")]
    [InlineData("""{"configOptions":[{"category":"model","id":5,"currentValue":"other","options":[{"value":"model"}]}]}""", "model", false, false, null)]
    [InlineData("""{"configOptions":[{"category":"model","id":"pick","currentValue":"other","options":[{"value":"other"}]}]}""", "model", false, false, null)]
    [InlineData("""{"configOptions":[{"category":"model","id":"pick","currentValue":false,"options":[{"value":"model"}]}]}""", "model", false, false, null)]
    public void NamedModelPreflightUsesAdvertisedChoices(string json, string model, bool requireEvidence, bool expected, string? method)
    {
        using var data = JsonDocument.Parse(json);
        Assert.Equal(expected, AcpClientDriver.TryBuildModelRequestBody(data.RootElement, "fixture", model, out var request, requireEvidence));
        if (method is null) Assert.Null(request);
        else
        {
            using var envelope = JsonDocument.Parse(AcpClientDriver.WrapModelRequest(4, Assert.IsType<string>(request)));
            Assert.Equal(4, envelope.RootElement.GetProperty("id").GetInt32());
            Assert.Equal(method, envelope.RootElement.GetProperty("method").GetString());
        }
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("null", true)]
    [InlineData("false", false)]
    [InlineData("""{"configOptions":[{"category":"model","type":"boolean","currentValue":false}]}""", false)]
    [InlineData("""{"models":{"currentModelId":"model"}}""", true)]
    [InlineData("""{"models":{"currentModelId":"other"}}""", false)]
    [InlineData("""{"configOptions":[{"category":"model","currentValue":"other"}]}""", false)]
    [InlineData("""{"configOptions":[{"category":"model","currentValue":3}]}""", false)]
    public void ModelSwitchAcknowledgementMustNotReportAConflictingModel(string json, bool expected)
    {
        using var data = JsonDocument.Parse(json);
        Assert.Equal(expected, AcpClientDriver.HasNoReportedModelConflict(data.RootElement, "model"));
    }

    [Theory]
    [InlineData("2", ProviderHealth.AcpProtocolIncompatible)]
    [InlineData("\"1\"", ProviderHealth.Unverified)]
    [InlineData("null", ProviderHealth.Unverified)]
    public async Task IncompatibleOrMalformedBootstrapCannotReachSessionOrLogin(string versionJson, ProviderHealth expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var temp = Directory.CreateTempSubdirectory("libercode-acp-negotiate-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(temp.FullName, "fixture-agent"), """
                #!/bin/sh
                IFS= read -r req || exit 3
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":__VERSION__,"authMethods":[{"id":"fixture"}]}}'
                if IFS= read -r req; then printf '%s' "$req" > "$0.unexpected"; fi
                """.Replace("__VERSION__", versionJson, StringComparison.Ordinal));
            var instance = new ProviderInstanceInfo("fixture", ProviderDriverKind.AcpRegistry, "fixture", "", false, false, [],
                new ProviderConfiguration(BinaryPath: executable));
            var setup = new ProviderSetup(temp.FullName);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            var detected = await ExecutableFixture.RunAsync(() => setup.DetectAsync(instance, "", deadline.Token));
            Assert.Equal(expected, detected.Health);
            Assert.False(detected.Instance.IsAuthenticated);
            if (expected == ProviderHealth.AcpProtocolIncompatible) Assert.False(detected.Instance.IsAvailable);
            Assert.Empty(detected.Instance.Models);
            Assert.Empty(detected.AuthMethods!);
            var launch = new ProviderLaunch(executable, [], new Dictionary<string, string>());
            var auth = new ProviderAuthMethod("fixture", "fixture", "agent", [], []);
            Assert.False(await ExecutableFixture.RunAsync(() => setup.AuthenticateAcpAsync(launch, auth, deadline.Token)));
            Assert.False(File.Exists(executable + ".unexpected"));
        }
        finally { temp.Delete(recursive: true); }
    }
}
