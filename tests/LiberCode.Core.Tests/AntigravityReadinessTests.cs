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

    [Fact]
    public async Task PickerReadsVerifiedMetadataWithoutLaunchingOrClaimingAuthentication()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await WriteInventoryFixture();
        var provider = Instance(new(BinaryPath: binary, LoginMethod: "agent-platform", CloudProject: "current", CloudRegion: "us"));
        var setup = new ProviderSetup(Path.Combine(_root.FullName, "data"));
        const string originalSecret = "first-test-key";

        await ReplyWith(binary, """{"sessionId":"fixture","models":{"availableModels":[{"modelId":"verified"}]}}""");
        Assert.Equal(ProviderHealth.Ready, (await DetectFixture(setup, provider, originalSecret)).Health);
        File.Delete(binary + ".spawn-marker");

        var cached = setup.InspectCachedAntigravityReadiness(provider, originalSecret, default);
        Assert.False(File.Exists(binary + ".spawn-marker"));
        Assert.Equal(ProviderHealth.Unverified, cached.Health);
        Assert.False(cached.Instance.IsAuthenticated);
        Assert.Equal("verified", Assert.Single(cached.Instance.Models).Id);

        var otherProject = provider with { Configuration = provider.Configuration! with { CloudProject = "different" } };
        Assert.Empty(setup.InspectCachedAntigravityReadiness(otherProject, originalSecret, default).Instance.Models);
        Assert.Empty(setup.InspectCachedAntigravityReadiness(provider, originalSecret, default).Instance.Models);
        await DetectFixture(setup, provider, originalSecret);
        Assert.Empty(setup.InspectCachedAntigravityReadiness(provider, "rotated-test-key", default).Instance.Models);
        Assert.Empty(setup.InspectCachedAntigravityReadiness(provider, originalSecret, default).Instance.Models);
    }

    [Theory]
    [InlineData("""{"sessionId":"fixture"}""")]
    [InlineData("""{"sessionId":"fixture","models":{"availableModels":[{"name":"bad-entry"}]}}""")]
    public async Task UnknownInventoryCanRetainVerifiedMetadataButAnExplicitEmptyReplacesIt(string unknown)
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await WriteInventoryFixture();
        var provider = Instance(new(BinaryPath: binary, LoginMethod: "gemini-api-key"));
        const string secret = "fixture-only-key";
        var setup = new ProviderSetup(Path.Combine(_root.FullName, "data"));

        await ReplyWith(binary, """{"sessionId":"fixture","models":{"availableModels":[{"modelId":"verified"}]}}""");
        await DetectFixture(setup, provider, secret);

        await ReplyWith(binary, unknown);
        var inconclusive = await DetectFixture(setup, provider, secret);
        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, inconclusive.Health);
        Assert.False(inconclusive.Instance.IsAuthenticated);
        Assert.Equal("verified", Assert.Single(inconclusive.Instance.Models).Id);

        await ReplyWith(binary, """{"sessionId":"fixture","models":{"availableModels":[]}}""");
        var empty = await DetectFixture(setup, provider, secret);
        Assert.Equal(ProviderHealth.Ready, empty.Health);
        Assert.Empty(empty.Instance.Models);
        Assert.Empty(setup.InspectCachedAntigravityReadiness(provider, secret, default).Instance.Models);
    }

    [Fact]
    public async Task SignedOutClearsCacheAndUnobservableOAuthAccountIsNeverCached()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await WriteInventoryFixture();
        var provider = Instance(new(BinaryPath: binary, LoginMethod: "gemini-api-key"));
        const string secret = "fixture-only-key";
        var setup = new ProviderSetup(Path.Combine(_root.FullName, "data"));
        const string catalog = """{"sessionId":"fixture","models":{"availableModels":[{"modelId":"verified"}]}}""";
        await ReplyWith(binary, catalog);
        await DetectFixture(setup, provider, secret);
        await File.WriteAllTextAsync(binary + ".reply", """{"jsonrpc":"2.0","id":2,"error":{"code":-32000,"message":"sign in"}}""");
        Assert.Equal(ProviderHealth.SignedOut, (await DetectFixture(setup, provider, secret)).Health);
        Assert.Empty(setup.InspectCachedAntigravityReadiness(provider, secret, default).Instance.Models);

        var oauth = provider with { Configuration = new(BinaryPath: binary, LoginMethod: "oauth-personal") };
        await ReplyWith(binary, catalog);
        Assert.Equal(ProviderHealth.Ready, (await DetectFixture(setup, oauth, "")).Health);
        Assert.Empty(setup.InspectCachedAntigravityReadiness(oauth, "", default).Instance.Models);
    }

    private Task<string> WriteInventoryFixture() => ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agy"), """
        #!/bin/sh
        : > "$0.spawn-marker"
        IFS= read -r req || exit 3
        printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1}}'
        IFS= read -r req || exit 4
        cat "$0.reply"
        printf '\n'
        """);

    private static Task ReplyWith(string binary, string result) => File.WriteAllTextAsync(binary + ".reply",
        "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":" + result + "}");

    private static async Task<ProviderDetection> DetectFixture(ProviderSetup setup, ProviderInstanceInfo provider, string secret)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await ExecutableFixture.RunAsync(() => setup.DetectAsync(provider, secret, deadline.Token));
    }

    private static ProviderInstanceInfo Instance(ProviderConfiguration config) =>
        new("agy", ProviderDriverKind.Antigravity, "Antigravity fixture", "", false, false, [], config);

    public void Dispose() => _root.Delete(recursive: true);
}
