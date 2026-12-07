using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PiProviderDetectionTests
{
    [Theory]
    [InlineData("ready", ProviderHealth.Ready)]
    [InlineData("empty", ProviderHealth.SignedOut)]
    [InlineData("bad-json", ProviderHealth.ReadyWithUnknownLogin)]
    [InlineData("bad-rpc", ProviderHealth.ReadyWithUnknownLogin)]
    [InlineData("bad-version", ProviderHealth.Unverified)]
    [InlineData("version-exit", ProviderHealth.Unverified)]
    [InlineData("trust-dialog", ProviderHealth.Ready)]
    [InlineData("missing-default-credentials", ProviderHealth.Ready)]
    [InlineData("runtime-key", ProviderHealth.Ready)]
    [InlineData("provider-available", ProviderHealth.Ready)]
    public async Task StatusUsesInstalledVersionThenOfflineInventory(string scenario, ProviderHealth health)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("libercode-pi-probe-");
        try
        {
            var args = scenario == "runtime-key" ? "--provider=fixtures --model=selected --api-key fixture-value"
                : "--provider=fixtures --model=selected --custom='config value'";
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(dir.FullName, "pi"), $$$$"""
                #!/bin/sh
                scenario='{{{{scenario}}}}'
                [ "$MISE_OFFLINE" = 1 ] || exit 2
                case "$PWD" in */provider-probe/pi) ;; *) exit 3 ;; esac
                if [ "$#" = 1 ] && [ "$1" = '--version' ]; then
                  echo version >> invocations
                  [ "$scenario" != 'version-exit' ] || exit 1
                  if [ "$scenario" = 'bad-version' ]; then echo 'not a version'; exit 0; fi
                  echo 'pi v1.4.0' >&2
                  exit 0
                fi
                if [ "$1" = 'auth' ]; then
                  echo auth >> invocations
                  [ "$*" = 'auth check --provider unavailable --json --no-refresh' ] || exit 4
                  echo '{"reason":"credentials_not_configured"}'
                  exit 1
                fi
                case "$*" in
                  *'--mode rpc --no-session --provider fixtures --model selected '*'--offline'*) ;;
                  *) exit 5 ;;
                esac
                echo rpc >> invocations
                case "$*" in
                  *'--no-approve') echo declined >> invocations ;;
                  *) [ "$scenario" != 'trust-dialog' ] || exit 0 ;;
                esac
                if [ "$scenario" = 'runtime-key' ]; then
                  case "$*" in *'--api-key fixture-value'*) ;; *) exit 6 ;; esac
                else
                  case "$*" in *'--custom=config value'*) ;; *) exit 7 ;; esac
                fi
                IFS= read -r state || exit 8
                case "$state" in *'"id":"1","type":"get_state"'*) ;; *) exit 9 ;; esac
                case "$scenario" in
                  bad-json) echo '{broken'; exit 0 ;;
                  bad-rpc) echo '{"id":"1","type":"response","command":"get_state","success":false}'; exit 0 ;;
                  missing-default-credentials|runtime-key) model_provider=unavailable ;;
                  *) model_provider=fixtures ;;
                esac
                printf '{"id":"1","type":"response","command":"get_state","success":true,"data":{"model":{"provider":"%s","id":"selected"}}}\n' "$model_provider"
                IFS= read -r catalog || exit 10
                case "$catalog" in *'"id":"2","type":"get_available_models"'*) ;; *) exit 11 ;; esac
                if [ "$scenario" = empty ]; then
                  models='[]'
                else
                  models='[{"provider":"fixtures","id":"sample","name":"Sample"},{"provider":"fixtures","id":"sample","name":"Duplicate"}]'
                fi
                printf '{"id":"2","type":"response","command":"get_available_models","success":true,"data":{"models":%s}}\n' "$models"
                """ + "\n");
            var instance = new ProviderInstanceInfo("pi", ProviderDriverKind.Pi, "Pi", "", false, false, [],
                new(BinaryPath: cli, LaunchArguments: args, CustomModels: "fixtures/custom"));
            var result = await new ProviderSetup(dir.FullName).DetectAsync(instance, "");
            var calls = await File.ReadAllLinesAsync(Path.Combine(dir.FullName, "provider-probe", "pi", "invocations"));
            Assert.Equal(health, result.Health);
            Assert.Equal(health == ProviderHealth.Ready, result.Instance.IsAuthenticated);
            Assert.True(result.Instance.IsAvailable);
            if (health == ProviderHealth.Unverified)
            {
                Assert.Null(result.Version);
                Assert.Equal(["version"], calls);
                Assert.Empty(result.Instance.Models);
            }
            else
            {
                Assert.Equal("1.4.0", result.Version);
                Assert.Equal("version", calls[0]);
                if (health is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin)
                    Assert.Equal(health == ProviderHealth.Ready
                        ? ["default", "fixtures/sample", "fixtures/custom"]
                        : new[] { "default", "fixtures/custom" }, result.Instance.Models.Select(m => m.Id));
            }
            if (scenario == "trust-dialog") Assert.Equal(["version", "rpc", "rpc", "declined"], calls);
            if (scenario == "missing-default-credentials")
            {
                Assert.Contains("未配置 {1} 的凭据", result.Detail);
                Assert.Equal(["unavailable/selected", "unavailable"], result.DetailValues);
                Assert.Contains("auth", calls);
            }
            else Assert.DoesNotContain("auth", calls);
            if (scenario == "runtime-key")
            {
                Assert.Contains("没有该提供方的可用模型", result.Detail);
                Assert.DoesNotContain("fixture-value", result.Detail);
            }
            if (scenario == "provider-available") Assert.Null(result.Detail);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("--approve")]
    [InlineData("-a")]
    [InlineData("--mode=rpc")]
    [InlineData("--model --resume")]
    [InlineData("--provider=fixtures")]
    [InlineData("--fork other")]
    [InlineData("check my repo")]
    [InlineData("-- @file")]
    public void ProbeRejectsManagedFlagsAndPositionalPrompts(string args) =>
        Assert.NotNull(ProviderSetup.Validate(ProviderDriverKind.Pi, new(LaunchArguments: args), ""));

    [Fact]
    public async Task MissingExecutableDoesNotProbe()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-pi-missing-");
        try
        {
            var result = await new ProviderSetup(dir.FullName).DetectAsync(
                new("pi", ProviderDriverKind.Pi, "Pi", "", false, false, [], new(BinaryPath: Path.Combine(dir.FullName, "absent"))), "");
            Assert.Equal(ProviderHealth.Missing, result.Health);
            Assert.False(result.Instance.IsAvailable);
            Assert.Contains("@earendil-works/pi-coding-agent", result.Detail);
            Assert.Empty(dir.EnumerateFileSystemInfos());
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void InventoryPreservesSubProviderImageInputAndModelSpecificThinkingChoices()
    {
        using var models = JsonDocument.Parse("""{"models":[{"provider":"p","id":"m","reasoning":true,"thinkingLevelMap":{"off":null,"medium":null,"xhigh":"extra"},"input":["text","image"]},{"provider":"q","id":"m","input":["text"]}]}""");
        using var state = JsonDocument.Parse("""{"model":{"provider":"p","id":"m"},"thinkingLevel":"medium"}""");
        var result = ProviderSetup.ParsePiModels(models.RootElement, state.RootElement);
        Assert.Equal(["p/m", "q/m"], result.Select(m => m.Id));
        Assert.Equal("p", result[0].SubProvider);
        Assert.True(result[0].SupportsImageInput);
        Assert.Equal(["minimal", "low", "high", "xhigh"], result[0].EffortLevels);
        Assert.Equal("high", result[0].DefaultEffort);
        Assert.Equal("Extra High", result[0].EffortOptions![^1].Label);
        Assert.False(result[1].SupportsImageInput);
        Assert.Empty(result[1].EffortLevels);
    }

    [Fact]
    public async Task WorkspaceCommandsUseOfflineModeAndPreserveSkills()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("libercode-pi-commands-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(dir.FullName, "pi"), """
                #!/bin/sh
                [ "$MISE_OFFLINE" = 1 ] || exit 2
                [ "$*" = '--mode rpc --no-session --offline' ] || exit 3
                IFS= read -r request || exit 4
                case "$request" in *'"id":"1","type":"get_commands"'*) ;; *) exit 5 ;; esac
                printf '%s\n' '{"id":"1","type":"response","command":"get_commands","success":true,"data":{"commands":[{"name":"review"},{"name":"skill:fixture","source":"skill","sourceInfo":{"path":"/fixture/SKILL.md"}}]}}'
                """ + "\n");
            var instance = new ProviderInstanceInfo("pi", ProviderDriverKind.Pi, "Pi", "", false, false, [], new(BinaryPath: cli));
            var result = await new ProviderSetup(dir.FullName).ReadComposerCapabilitiesAsync(instance, dir.FullName, "", default);
            Assert.Collection(result.Actions,
                slash => { Assert.Equal("review", slash.Name); Assert.False(slash.IsSkill); },
                skill => { Assert.Equal("fixture", skill.Name); Assert.True(skill.IsSkill); Assert.Equal("/fixture/SKILL.md", skill.FilePath); });
        }
        finally { dir.Delete(recursive: true); }
    }
}
