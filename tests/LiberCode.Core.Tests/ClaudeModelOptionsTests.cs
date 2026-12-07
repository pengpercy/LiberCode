using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeModelOptionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfiguredGatewayWithDuplicateDisplayNameDoesNotAcquireFirstPartyFallbackRows(bool failedCatalog)
    {
        if (OperatingSystem.IsWindows()) return;
        using var folder = new FixtureDirectory();
        var binary = await folder.ScriptAsync("""
            if [ "$1" = '--version' ]; then
                printf '%s\n' '2.1.324 (Claude Code)'
            elif [ "$1 $2" = 'auth status' ]; then
                printf '%s\n' '{"loggedIn":true}'
            else
                IFS= read -r init || exit 2
                case "$CLAUDE_CONFIG_DIR" in
                    */fixture-gateway)
                        [ "$ANTHROPIC_BASE_URL" = 'https://gateway.example.invalid' ] || exit 3
                        printf '%s\n' '{"type":"control_response","response":{"subtype":"__GATEWAY_REPLY__","request_id":"models","response":{"models":[{"value":"claude-sonnet-4-6","supportsEffort":false}]}}}'
                        ;;
                    */fixture-first-party)
                        printf '%s\n' '{"type":"control_response","response":{"subtype":"error","request_id":"models"}}'
                        ;;
                    *) exit 4 ;;
                esac
            fi
            """.Replace("__GATEWAY_REPLY__", failedCatalog ? "error" : "success", StringComparison.Ordinal));
        var firstParty = new ProviderInstanceInfo("personal", ProviderDriverKind.Claude, "Claude Code", "", false, false, [],
            new(BinaryPath: binary, HomePath: Path.Combine(folder.Path, "fixture-first-party")));
        var gateway = firstParty with
        {
            InstanceId = "work",
            Configuration = firstParty.Configuration! with
            {
                ServerUrl = "https://gateway.example.invalid", HomePath = Path.Combine(folder.Path, "fixture-gateway")
            }
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var setup = new ProviderSetup(folder.Path);
        var gatewayResult = await setup.DetectAsync(gateway, "", timeout.Token);
        var firstPartyResult = await setup.DetectAsync(firstParty, "", timeout.Token);

        Assert.Equal("work", gatewayResult.Instance.InstanceId);
        Assert.Equal(gateway.Configuration, gatewayResult.Instance.Configuration);
        Assert.Equal("personal", firstPartyResult.Instance.InstanceId);
        Assert.Equal(firstParty.Configuration, firstPartyResult.Instance.Configuration);
        Assert.Equal(failedCatalog ? ProviderHealth.Unverified : ProviderHealth.ReadyWithUnknownLogin, gatewayResult.Health);
        Assert.False(gatewayResult.Instance.IsAuthenticated);
        Assert.Equal(ProviderHealth.Unverified, firstPartyResult.Health);
        Assert.False(firstPartyResult.Instance.IsAuthenticated);
        var firstPartyModels = firstPartyResult.Instance.Models;
        Assert.Contains(firstPartyModels, model => model.Id == "claude-opus-5-5");
        Assert.Contains("high", Assert.Single(firstPartyModels, model => model.Id == "claude-sonnet-4-6").EffortLevels);
        if (failedCatalog)
            Assert.Empty(gatewayResult.Instance.Models);
        else
        {
            var route = Assert.Single(gatewayResult.Instance.Models);
            Assert.Equal("claude-sonnet-4-6", route.Id);
            Assert.Empty(route.EffortLevels);
        }
    }

    [Theory]
    [InlineData("2.1.324", false, true, true)]
    [InlineData("2.1.324", true, false, true)]
    [InlineData("2.1.280", false, true, false)]
    public async Task ProbeUsesReportedRoutesAccountAndSettingsWithoutInventingEntitlements(
        string version, bool blockedFast, bool fast, bool ultracode)
    {
        if (OperatingSystem.IsWindows()) return;
        using var folder = new FixtureDirectory();
        var binary = await folder.ScriptAsync("""
            if [ "$1" = '--version' ]; then
                printf '%s\n' '__VERSION__ (Claude Code)'
            elif [ "$1 $2" = 'auth status' ]; then
                printf '%s\n' '{"loggedIn":true}'
            else
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"models","response":{"account":{"apiProvider":"firstParty"},"fast_mode_state":"off"__FAST_DISABLED__,"commands":[{"name":"workflows","builtin":true}],"models":[{"value":"opus","resolvedModel":"claude-opus-5-5","supportsFastMode":true},{"value":"claude-sonnet-4-6"},{"value":"claude-sonnet-4-6[1m]"},{"value":"claude-haiku-4-5"},{"value":"claude-opus-4-6","supportsFastMode":true},{"value":"gateway","supportsEffort":true,"supportedEffortLevels":["low","high"],"supportsFastMode":true}]}}}'
                IFS= read -r settings || exit 0
                case "$settings" in *'get_settings'*) ;; *) exit 3 ;; esac
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"effort-settings","response":{"sources":[{"settings":{"maxEffortLevel":"medium","modelSettings":{"opus[1m]":{"maxEffortLevel":"max"},"claude-sonnet-4-6":{"maxEffortLevel":"high"}}}},{"settings":{"modelSettings":{"us.anthropic.claude-opus-5-5-v1:0":{"maxEffortLevel":"high"},"claude-opus-5.5":{"maxEffortLevel":"low"}}}}]}}}'
            fi
            """.Replace("__VERSION__", version, StringComparison.Ordinal)
            .Replace("__FAST_DISABLED__", blockedFast ? ",\"fast_mode_disabled_reason\":\"org_disabled\"" : "", StringComparison.Ordinal));
        var provider = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Claude) with
        {
            Configuration = new(BinaryPath: binary)
        };
        var catalog = (await new ProviderSetup(folder.Path).DetectAsync(provider, "")).Instance.Models;
        var opus = Assert.Single(catalog, model => model.Id == "claude-opus-5-5");
        Assert.Equal(fast, opus.SupportsFastMode);
        Assert.Equal(ultracode, opus.SupportsUltracode);
        Assert.False(opus.SupportsThinkingToggle);
        Assert.Equal("Max (capped to High)", opus.EffortOptions!.Single(option => option.Id == "max").Label);
        Assert.Equal("Extra High (capped to High)", opus.EffortOptions!.Single(option => option.Id == "xhigh").Label);
        Assert.Null(opus.ContextWindows);
        Assert.Contains("max", opus.EffortLevels); // Preserve the user's stable selection.
        var sonnet = Assert.Single(catalog, model => model.Id == "claude-sonnet-4-6");
        Assert.Equal("200k", sonnet.DefaultContextWindow);
        Assert.Equal(new[] { "200k", "1m" }, sonnet.ContextWindows);
        Assert.Equal("Max", sonnet.EffortOptions!.Single(option => option.Id == "max").Label); // Already maps to high.
        Assert.True(Assert.Single(catalog, model => model.Id == "claude-haiku-4-5").SupportsThinkingToggle);
        Assert.Null(Assert.Single(catalog, model => model.Id == "claude-opus-4-6").ContextWindows);
        Assert.False(Assert.Single(catalog, model => model.Id == "claude-opus-4-6").SupportsFastMode);
        Assert.False(Assert.Single(catalog, model => model.Id == "gateway").SupportsFastMode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProbeIgnoresUnrelatedEnvelopesAndNeverUsesRejectedInitialization(bool reject)
    {
        if (OperatingSystem.IsWindows()) return;
        using var folder = new FixtureDirectory();
        var binary = await folder.ScriptAsync("""
            if [ "$1" = '--version' ]; then
                printf '%s\n' '2.1.324 (Claude Code)'
            elif [ "$1 $2" = 'auth status' ]; then
                printf '%s\n' '{"loggedIn":true}'
            else
                IFS= read -r init || exit 2
                printf '%s\n' '{"type":"system","response":{"subtype":"success","request_id":"models","response":{"models":[{"value":"unrelated"}]}}}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"old-models","response":{"models":[{"value":"stale"}]}}}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"__RESULT__","request_id":"models","response":{"models":[{"value":"current"}]}}}'
                IFS= read -r settings || exit 0
                printf '%s\n' '{"type":"system","response":{"subtype":"success","request_id":"effort-settings","response":{"effective":{"maxEffortLevel":"low"}}}}'
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"effort-settings","response":{"effective":{"maxEffortLevel":"high"}}}}'
            fi
            """.Replace("__RESULT__", reject ? "error" : "success", StringComparison.Ordinal));
        var provider = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Claude) with
        {
            Configuration = new(BinaryPath: binary)
        };
        var result = await new ProviderSetup(folder.Path).DetectAsync(provider, "");
        Assert.Equal(reject ? ProviderHealth.Unverified : ProviderHealth.Ready, result.Health);
        Assert.Equal(!reject, result.Instance.IsAuthenticated);
        var catalog = result.Instance.Models;
        Assert.DoesNotContain(catalog, model => model.Id is "unrelated" or "stale");
        Assert.Equal(!reject, catalog.Any(model => model.Id == "current"));
        var opus = Assert.Single(catalog, model => model.Id == "claude-opus-5-5");
        Assert.Equal(reject ? null : "high", opus.ClaudeMachineEffortCap);
    }

    [Theory]
    [InlineData("claude-haiku-4-5","default",false,null,null,null,"claude-haiku-4-5",null,"{\"alwaysThinkingEnabled\":false}")]
    [InlineData("claude-opus-5-5","high",null,true,true,null,"claude-opus-5-5","high","{\"ultracode\":true,\"fastMode\":true}")]
    [InlineData("claude-sonnet-4-6","max",null,null,null,"1m","claude-sonnet-4-6[1m]","high",null)]
    [InlineData("claude-opus-4-6[1m]","high",null,null,null,"200k","claude-opus-4-6","high",null)]
    [InlineData("gateway","default",null,null,null,"1m","gateway",null,null)]
    public async Task ExplicitOptionsCompileToSessionOnlyFlagsWithoutChangingUnrelatedEffort(
        string model, string effort, bool? thinking, bool? ultracode, bool? fast, string? context,
        string expectedModel, string? expectedEffort, string? expectedSettings)
    {
        if (OperatingSystem.IsWindows()) return;
        using var folder = new FixtureDirectory();
        var binary = await folder.ScriptAsync("""
            printf '%s\n' "$@" > arguments
            IFS= read -r init || exit 2
            printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{"fast_mode_state":"off","fast_mode_disabled_reason":"org_disabled"}}}'
            IFS= read -r input || exit 3
            case "$input" in
              *apply_flag_settings*)
                printf '%s\n' "$input" > settings
                printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-model-settings","response":{}}}'
                IFS= read -r input || exit 4;;
            esac
            printf '%s\n' '{"type":"result","result":"Okay"}'
            IFS= read -r more || true
            """);
        var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, model, effort,
            ServiceTier: fast == true ? "fast" : fast == false ? "standard" : null,
            Thinking: thinking, Ultracode: ultracode, ContextWindow: context);
        var events = await RunAsync(folder.Path, binary, selection);
        Assert.Contains(events, evt => evt.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal(expectedSettings?.Contains("fastMode") == true,
            events.Any(evt => evt.Kind == ProviderStreamEventKind.PermissionNotice && evt.Text.Contains("快速模式")));
        var args = await File.ReadAllLinesAsync(System.IO.Path.Combine(folder.Path, "arguments"));
        Assert.Equal(expectedModel, Argument("--model"));
        Assert.Equal(expectedEffort, Argument("--effort"));
        var settingsPath = System.IO.Path.Combine(folder.Path, "settings");
        if (ultracode is not null || fast is not null)
        {
            Assert.Null(Argument("--settings"));
            using var settings = JsonDocument.Parse(await File.ReadAllTextAsync(settingsPath));
            using var expected = JsonDocument.Parse(expectedSettings!);
            Assert.True(JsonElement.DeepEquals(expected.RootElement, settings.RootElement.GetProperty("request").GetProperty("settings")));
        }
        else
        {
            Assert.Equal(expectedSettings, Argument("--settings"));
            Assert.False(File.Exists(settingsPath));
        }
        Assert.Equal("default", Argument("--permission-mode"));
        string? Argument(string flag) => Array.IndexOf(args, flag) is var i && i >= 0 ? args[i + 1] : null;
    }

    [Fact]
    public async Task ExplicitSettingsDoNotReplaceCustomSettingsArgument()
    {
        if (OperatingSystem.IsWindows()) return;
        using var folder = new FixtureDirectory();
        var binary = await folder.ScriptAsync("touch started");
        var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "claude-haiku-4-5", "",
            Thinking: false);
        var failure = Assert.Single(await RunAsync(folder.Path, binary, selection, ["--settings=existing.json"]));
        Assert.Equal(ProviderStreamEventKind.Error, failure.Kind);
        Assert.False(File.Exists(System.IO.Path.Combine(folder.Path, "started")));
    }

    [Fact]
    public void ExistingSelectionsAndExplicitFalseSettingsRoundTripWithGeneratedJson()
    {
        var old = JsonSerializer.Deserialize(
            """{"instanceId":"fixture","driver":1,"modelId":"claude-haiku-4-5","effort":""}""",
            LiberCodeJsonContext.Default.ModelSelection);
        Assert.NotNull(old);
        Assert.Null(old.ContextWindow);
        Assert.Null(old.Thinking);
        var updated = old with { Thinking = false, ContextWindow = "1m" };
        var json = JsonSerializer.Serialize(updated, LiberCodeJsonContext.Default.ModelSelection);
        Assert.Equal(updated, JsonSerializer.Deserialize(json, LiberCodeJsonContext.Default.ModelSelection));
    }

    private static async Task<List<ProviderStreamEvent>> RunAsync(string folder, string binary, ModelSelection selection,
        string[]? extra = null)
    {
        var request = new ProviderTurnRequest(folder, "test", selection, RuntimeMode.ApprovalRequired,
            InteractionMode.Default, new(binary, extra ?? [], new Dictionary<string, string>()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        List<ProviderStreamEvent> events = [];
        await foreach (var evt in new ClaudeCliDriver().ExecuteTurnAsync(request, timeout.Token)) events.Add(evt);
        return events;
    }

    private sealed class FixtureDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-claude-options-");
        public string Path => _directory.FullName;
        public async Task<string> ScriptAsync(string content)
        {
            if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            var path = System.IO.Path.Combine(Path, "fixture-claude");
            await ExecutableFixture.WriteAsync(path, "#!/bin/sh\n" + content + "\n");
            return path;
        }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
