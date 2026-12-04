using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AntigravityReadinessTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-agy-readiness-");

    [Fact]
    public async Task ColdReadinessNeitherLaunchesNorClaimsAuthOrConfiguredModels()
    {
        if (OperatingSystem.IsWindows()) return;
        var executable = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agy"), """
            #!/bin/sh
            : > "$0.spawn-marker"
            IFS= read -r req || exit 3
            printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
            IFS= read -r req || exit 4
            printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture","models":{"currentModelId":"test-model","availableModels":[{"modelId":"test-model","name":"Test Model"}]}}}'
            """);
        var marker = executable + ".spawn-marker";
        var provider = Instance(new ProviderConfiguration(BinaryPath: executable, CustomModels: "local-config-only"));
        var dataDir = Path.Combine(_root.FullName, "data");

        var cold = ProviderSetup.InspectLocalAntigravityReadiness(provider, "", default);
        Assert.Equal(ProviderHealth.Unverified, cold.Health);
        Assert.True(cold.Instance.IsAvailable);
        Assert.False(cold.Instance.IsAuthenticated);
        Assert.Empty(cold.Instance.Models);
        Assert.Equal(executable, cold.Executable);
        Assert.False(File.Exists(marker));
        Assert.False(Directory.Exists(dataDir));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var live = await ExecutableFixture.RunAsync(() => new ProviderSetup(dataDir).DetectAsync(provider, "", deadline.Token));
        Assert.Equal(ProviderHealth.Ready, live.Health);
        Assert.True(live.Instance.IsAuthenticated);
        Assert.Contains(live.Instance.Models, model => model.Id == "test-model");
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public void ColdReadinessCanReportMissingWithoutTurningItIntoSignedOut()
    {
        var provider = Instance(new ProviderConfiguration(BinaryPath: Path.Combine(_root.FullName, "missing")));
        var result = ProviderSetup.InspectLocalAntigravityReadiness(provider, "", default);

        Assert.Equal(ProviderHealth.Missing, result.Health);
        Assert.False(result.Instance.IsAvailable);
        Assert.False(result.Instance.IsAuthenticated);
    }

    [Fact]
    public void ColdReadinessStillValidatesRequiredCredentialConfiguration()
    {
        var provider = Instance(new ProviderConfiguration(LoginMethod: "gemini-api-key"));
        var result = ProviderSetup.InspectLocalAntigravityReadiness(provider, "", default);

        Assert.Equal(ProviderHealth.Misconfigured, result.Health);
        Assert.Empty(result.Instance.Models);
    }

    private static ProviderInstanceInfo Instance(ProviderConfiguration config) =>
        new("agy", ProviderDriverKind.Antigravity, "Antigravity fixture", "", false, false, [], config);

    public void Dispose() => _root.Delete(recursive: true);
}
