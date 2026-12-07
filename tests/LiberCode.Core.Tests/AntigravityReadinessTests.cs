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

    [Fact]
    public async Task PassiveHealthDoesNotExecuteACustomLauncherOrOpenItsProfile()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await WriteInventoryFixture();
        var setup = new ProviderSetup(_root.FullName);
        var provider = Instance(new(BinaryPath: binary));
        var result = await setup.CheckAntigravityHealthAsync(provider, "", default);
        Assert.Equal(ProviderHealth.InstalledWithUncheckedLogin, result.Health);
        Assert.True(result.Instance.IsAvailable);
        Assert.False(result.Instance.IsAuthenticated);
        Assert.Empty(result.Instance.Models);
        Assert.Null(result.Version);
        Assert.Contains("尚未检查 Google", result.Detail);
        Assert.False(File.Exists(binary + ".spawn-marker"));
        Assert.False(Directory.Exists(Path.Combine(_root.FullName, "providers")));
    }

    [Fact]
    public async Task PassiveHealthDistinguishesWrongExecutableAndMissingCredentials()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "another-agent"), "#!/bin/sh\nexit 1\n");
        var setup = new ProviderSetup(_root.FullName);
        var wrong = await setup.CheckAntigravityHealthAsync(Instance(new(BinaryPath: binary)), "", default);
        Assert.Equal(ProviderHealth.Missing, wrong.Health);
        Assert.Contains("不是 agy CLI", wrong.Detail);
        var unconfigured = await setup.CheckAntigravityHealthAsync(
            Instance(new(BinaryPath: binary, LoginMethod: "gemini-api-key")), "", default);
        Assert.Equal(ProviderHealth.Misconfigured, unconfigured.Health);
        Assert.Contains("提供方设置中输入 Gemini API 密钥", unconfigured.Detail);
    }

    [Theory]
    [InlineData("1.4.0", false, "1.4.0")]
    [InlineData("1.5.1", true, "1.5.1")]
    [InlineData("1.8.0-nightly", true, "1.8.0-nightly")]
    [InlineData("1.8.0", false, null)]
    public async Task PathProbeUsesOnlyVersionAndAcpHelpAndDoesNotSelfUpdate(string release, bool helpWorks, string? expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agy"), $$"""
            #!/bin/sh
            [ "$AGY_CLI_DISABLE_AUTO_UPDATE" = true ] && [ "$MISE_OFFLINE" = 1 ] || exit 2
            if IFS= read -r unexpected; then exit 3; fi
            echo "$*" >> "$0.calls"
            case "$*" in
              --version) echo 'agy_acp_server_{{release}}';;
              'acp --help') exit {{(helpWorks ? 0 : 1)}};;
              *) exit 4;;
            esac
            """ + "\n");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var calls = binary + ".calls";
        var expectedCalls = new[] { "--version", "acp --help" };
        string? actual = null;
        // The probe reports a spawn failure (including Linux ETXTBSY right after the
        // fixture is written) as a null result instead of throwing, so retry until both
        // child processes actually ran.
        for (var attempt = 0; attempt < 40; attempt++)
        {
            File.Delete(calls);
            actual = await ProviderSetup.ProbeAntigravityPathAsync(new(binary, ["do-not-use"], new Dictionary<string, string>()), deadline.Token);
            if (File.Exists(calls) && (await File.ReadAllLinesAsync(calls, deadline.Token)).SequenceEqual(expectedCalls)) break;
            await Task.Delay(25, deadline.Token);
        }
        Assert.Equal(expected, actual);
        Assert.Equal(expectedCalls, await File.ReadAllLinesAsync(calls, deadline.Token));
    }

    [Theory]
    [InlineData("-32000", "any provider message", ProviderHealth.SignedOut)]
    [InlineData("-32603", "No browser is available here. Use another device.", ProviderHealth.SignedOut)]
    [InlineData("-32603", "Unauthorized backend request", ProviderHealth.Unverified)]
    [InlineData("-32603", "proxy error", ProviderHealth.ModelCatalogUnavailable)]
    public async Task ExplicitRefreshOnlyTreatsUpstreamAuthenticationErrorsAsSignedOut(string code, string message, ProviderHealth health)
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await WriteInventoryFixture();
        const string socks = ""","data":{"details":"fixture-sensitive: python-socks is required to use a SOCKS proxy"}""";
        var data = health == ProviderHealth.ModelCatalogUnavailable ? socks : "";
        await File.WriteAllTextAsync(binary + ".reply", $"{{\"jsonrpc\":\"2.0\",\"id\":2,\"error\":{{\"code\":{code},\"message\":\"{message}\"{data}}}}}");
        var result = await DetectFixture(new(_root.FullName), Instance(new(BinaryPath: binary)), "");
        Assert.Equal(health, result.Health);
        Assert.False(result.Instance.IsAuthenticated);
        if (health == ProviderHealth.SignedOut) Assert.Contains("登录 Antigravity，再刷新模型", result.Detail);
        if (health == ProviderHealth.ModelCatalogUnavailable)
        {
            Assert.Contains("python-socks", result.Detail);
            Assert.DoesNotContain("fixture-sensitive", result.Detail);
        }
    }

    [Fact]
    public async Task RestrictedNativeVersionStopsBeforeSessionNew()
    {
        if (OperatingSystem.IsWindows()) return;
        var binary = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "agy"), """
            #!/bin/sh
            IFS= read -r request || exit 3
            printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":1,"agentInfo":{"version":"1.5.0"}}}'
            IFS= read -r request && echo "$request" > "$0.unexpected" || :
            """ + "\n");
        var result = await DetectFixture(new(_root.FullName), Instance(new(BinaryPath: binary)), "");
        Assert.Equal(ProviderHealth.AntigravityRuntimeIncompatible, result.Health);
        Assert.Equal("1.5.0", result.Version);
        Assert.Equal(["1.5.0", binary], result.DetailValues);
        Assert.False(File.Exists(binary + ".unexpected"));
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
