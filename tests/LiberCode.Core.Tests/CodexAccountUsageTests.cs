using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexAccountUsageTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-account-usage-");

    [Fact]
    public void OfficialWindowShapeDistinguishesZeroFromMissingMalformedOrExpiredData()
    {
        var observed = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        using var data = JsonDocument.Parse("""
            {"rateLimitsByLimitId":{"codex":{"limitId":"codex",
                "primary":{"usedPercent":0,"windowDurationMins":300,"resetsAt":1800000120},
                "secondary":{"usedPercent":"0","windowDurationMins":-1,"resetsAt":1799999999},
                "individualLimit":{"remainingPercent":0,"resetsAt":1800000000000},
                "credits":{"balance":"1000"}}, "foreign":{"primary":{"usedPercent":1}}}}
            """);
        var result = Assert.IsAssignableFrom<IReadOnlyList<AccountUsageWindow>>(
            ProviderSetup.ReadAccountUsageWindows(data.RootElement, observed));
        Assert.Equal(new(AccountUsageWindowKind.Primary, 0m, 300, observed.AddMinutes(2)), result[0]);
        Assert.Equal(new(AccountUsageWindowKind.Secondary, null, null, null), result[1]);
        Assert.Equal(new(AccountUsageWindowKind.Individual, 0m, null, null), result[2]);
        Assert.Equal(3, result.Count); // Fictitious credits/cost never enter the UI model.
        using var noDefault = JsonDocument.Parse("""
            {"rateLimitsByLimitId":{"foreign":{"primary":{"usedPercent":0}}},"rateLimits":{"primary":{"usedPercent":0}}}
            """);
        Assert.Null(ProviderSetup.ReadAccountUsageWindows(noDefault.RootElement, observed));
        using var badId = JsonDocument.Parse("""{"rateLimits":{"limitId":"foreign","primary":{"usedPercent":0}}}""");
        Assert.Null(ProviderSetup.ReadAccountUsageWindows(badId.RootElement, observed));
        using var legacy = JsonDocument.Parse("""{"rateLimits":{"primary":null,"secondary":{"usedPercent":-1,"resetsAt":1900000000}}}""");
        var unknown = Assert.IsAssignableFrom<IReadOnlyList<AccountUsageWindow>>(
            ProviderSetup.ReadAccountUsageWindows(legacy.RootElement, observed));
        Assert.All(unknown, window => Assert.True(window.Percent is null && window.ResetAt is null));
    }

    [Fact]
    public async Task FreshLocalServerReadsOnlySelectedAccountAndNeverOpensAConversation()
    {
        if (OperatingSystem.IsWindows()) return;
        var first = await PrepareAsync("profile-a", "ready", 0);
        var second = await PrepareAsync("profile-b", "ready", 47);
        var results = await Task.WhenAll(Read(first), Read(second));
        Assert.All(results, result => Assert.Equal(AccountUsageReadStatus.Ready, result.Status));
        Assert.Equal("•••@fixture.invalid", results[0].AccountLabel);
        Assert.Equal(results[0].AccountLabel, results[1].AccountLabel); // Same email does not correlate registrations.
        Assert.Equal(0m, results[0].Windows![0].Percent);
        Assert.Equal(47m, results[1].Windows![0].Percent);
        Assert.Null(results[0].Windows![1].Percent);
        foreach (var profile in new[] { "profile-a", "profile-b" })
        {
            var lines = File.ReadAllLines(Path.Combine(_root.FullName, profile, "trace"));
            Assert.Equal(["initialize", "initialized", "account/read:false", "account/rateLimits/read", "account/read:false"], lines);
        }
    }

    [Theory]
    [InlineData("identity-changed", AccountUsageReadStatus.IdentityChanged)]
    [InlineData("same-email-replaced-auth", AccountUsageReadStatus.IdentityChanged)]
    [InlineData("account-notification", AccountUsageReadStatus.IdentityChanged)]
    [InlineData("wrong-namespace", AccountUsageReadStatus.SnapshotUnavailable)]
    [InlineData("api-account", AccountUsageReadStatus.IdentityUnavailable)]
    public async Task UnknownOrForeignAccountResultNeverPublishesAnAccountBalance(string scenario, AccountUsageReadStatus expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync("profile", scenario, 0);
        var result = await Read(launch);
        Assert.Equal(expected, result.Status);
        Assert.Null(result.AccountLabel);
        Assert.Null(result.ObservedAt);
        Assert.Null(result.Windows);
    }

    [Fact]
    public async Task MissingBindingOrCustomAuthenticationHasNoFallback()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync("profile", "ready", 0);
        var home = launch.Environment["CODEX_HOME"];
        File.Delete(Path.Combine(home, "auth.json"));
        Assert.Equal(AccountUsageReadStatus.IdentityUnavailable, (await Read(launch)).Status);
        Assert.False(File.Exists(Path.Combine(home, "trace")));
        Assert.Equal(AccountUsageReadStatus.UnsupportedRoute, (await Read(launch with
        {
            Environment = new Dictionary<string, string>(launch.Environment) { ["OPENAI_BASE_URL"] = "https://fixture.invalid" }
        })).Status);
        var fixture = new ProviderSetup(_root.FullName);
        var provider = new ProviderInstanceInfo("fixture-id", ProviderDriverKind.Codex, "fixture", "", false, false, [],
            Configuration: new(RemoteHost: "not-contacted.invalid"));
        Assert.Equal(AccountUsageReadStatus.UnsupportedRoute, (await fixture.ReadAccountUsageAsync(provider)).Status);
    }

    [Fact]
    public async Task AStaleFileCannotAuthorizeAnExplicitKeyringRoute()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync("profile", "ready", 12);
        var provider = new ProviderInstanceInfo("fixture-id", ProviderDriverKind.Codex, "fixture", "", false, false, []);
        var config = Path.Combine(launch.Environment["CODEX_HOME"], "config.toml");
        await File.WriteAllTextAsync(config, """cli_auth_credentials_store = "keyring" """);
        Assert.Equal(AccountUsageReadStatus.IdentityUnavailable, (await Read(launch)).Status);
        Assert.Null(ProviderSetup.UsageRecoveryCredentialProof(provider, launch));
        Assert.False(File.Exists(Path.Combine(launch.Environment["CODEX_HOME"], "trace")));
        await File.WriteAllTextAsync(config, """cli_auth_credentials_store = "file" """);
        Assert.Equal(AccountUsageReadStatus.Ready, (await Read(launch)).Status);
    }

    [Fact]
    public async Task RecoveryProofChangesWithAccountEvenWhenInstanceAndFilePathDoNot()
    {
        if (OperatingSystem.IsWindows()) return;
        var launch = await PrepareAsync("profile", "ready", 0);
        var provider = new ProviderInstanceInfo("fixture-id", ProviderDriverKind.Codex, "fixture", "", false, false, []);
        var prior = ProviderSetup.UsageRecoveryCredentialProof(provider, launch);
        Assert.Equal(64, prior?.Length);
        var file = Path.Combine(launch.Environment["CODEX_HOME"], "auth.json");
        await File.WriteAllTextAsync(file,
            """{"auth_mode":"chatgpt","tokens":{"account_id":"different-workspace","access_token":"synthetic"}}""");
        var current = ProviderSetup.UsageRecoveryCredentialProof(provider, launch);
        Assert.Equal(64, current?.Length);
        Assert.NotEqual(prior, current);
        File.Delete(file);
        Assert.Null(ProviderSetup.UsageRecoveryCredentialProof(provider, launch));
    }

    private static async Task<AccountUsageReading> Read(ProviderLaunch launch)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        return await ProviderSetup.ReadCodexAccountUsageAsync(launch, stop.Token);
    }

    private async Task<ProviderLaunch> PrepareAsync(string name, string scenario, int percent)
    {
        var home = _root.CreateSubdirectory(name).FullName;
        await File.WriteAllTextAsync(Path.Combine(home, "auth.json"),
            """{"auth_mode":"chatgpt","tokens":{"account_id":"fixture-local-binding","access_token":"synthetic"}}""");
        var script = await ExecutableFixture.WriteAsync(Path.Combine(home, "codex-fixture"), """
            #!/usr/bin/env python3
            import json, os, sys, time
            from pathlib import Path
            scenario = os.environ["ACCOUNT_TEST_SCENARIO"]
            home = Path(os.environ["CODEX_HOME"])
            count = 0
            for line in sys.stdin:
                msg = json.loads(line); method = msg["method"]
                with (home / "trace").open("a") as trace:
                    trace.write(method + (":" + str(msg["params"]["refreshToken"]).lower() if method == "account/read" else "") + "\n")
                if "id" not in msg:
                    continue
                id = msg["id"]
                result = {}
                if method == "account/read":
                    count += 1
                    name = "other@fixture.invalid" if scenario == "identity-changed" and count > 1 else "test@fixture.invalid"
                    result = {"account":{"type":"apiKey" if scenario == "api-account" else "chatgpt","email":name,"planType":"plus"}}
                if method == "account/rateLimits/read":
                    if scenario == "same-email-replaced-auth":
                        (home / "auth.json").write_text('{"auth_mode":"chatgpt","tokens":{"account_id":"other-workspace","access_token":"synthetic"}}')
                    if scenario == "account-notification":
                        print(json.dumps({"method":"account/updated","params":{}}), flush=True)
                    key = "unrelated" if scenario == "wrong-namespace" else "codex"
                    result = {"rateLimitsByLimitId":{key:{"limitId":key,"primary":{
                        "usedPercent":int(os.environ["ACCOUNT_TEST_PERCENT"]), "resetsAt":int(time.time())+240}}}}
                print(json.dumps({"id":id,"result":result}), flush=True)
            """);
        return new(script, [], new Dictionary<string, string>
        {
            ["CODEX_HOME"] = home,
            ["ACCOUNT_TEST_SCENARIO"] = scenario,
            ["ACCOUNT_TEST_PERCENT"] = percent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["OPENAI_API_KEY"] = "", ["CODEX_API_KEY"] = "", ["OPENAI_BASE_URL"] = "", ["CODEX_OPENAI_BASE_URL"] = ""
        });
    }

    public void Dispose() => _root.Delete(recursive: true);
}
