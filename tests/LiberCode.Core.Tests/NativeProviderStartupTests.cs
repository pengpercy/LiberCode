using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeProviderStartupTests
{
    [Fact]
    public void MuseOnlyUsesItsOwnCredentialsAndDisablesImplicitUpdates()
    {
        var launch = new ProviderLaunch("muse", [], new Dictionary<string, string>
        {
            ["mEtA_aPi_KeY"] = "not-a-real-key",
            ["MUSE_NO_AUTO_UPDATE"] = "0",
            ["HTTPS_PROXY"] = "http://127.0.0.1:8100"
        });
        var prepared = ProviderSetup.PrepareMuseLaunch(launch);
        Assert.DoesNotContain(prepared.Environment.Keys, key => key.Equals("META_API_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("META_API_KEY", prepared.RemovedEnvironment);
        Assert.Equal("1", prepared.Environment["MUSE_NO_AUTO_UPDATE"]);
        Assert.Equal(launch.Environment["HTTPS_PROXY"], prepared.Environment["HTTPS_PROXY"]);
        var remote = launch with { Remote = new("muse-device", ".") };
        Assert.Same(remote, ProviderSetup.PrepareMuseLaunch(remote));
    }

    [Theory]
    [InlineData(0, "models", ProviderHealth.ReadyWithUnknownLogin)]
    [InlineData(0, "empty", ProviderHealth.ReadyWithUnknownLogin)]
    [InlineData(0, "wrong-provider", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData(0, "malformed", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData(12, "failed", ProviderHealth.Unverified)]
    [InlineData(12, "incomplete", ProviderHealth.Unverified)]
    public async Task MuseProbeChecksVersionBeforeReadOnlyMsp(int code, string scenario, ProviderHealth expectedHealth)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-muse-startup-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "muse"), $$$"""
                #!/bin/sh
                [ "$MUSE_NO_AUTO_UPDATE" = "1" ] && [ "$MISE_OFFLINE" = "1" ] || exit 3
                case "$1" in
                  --version)
                    printf '%s\n' version > "$0.trace"
                    printf '%s\n' 'muse 1.2.3-R57.2'
                    if [ '{{{scenario}}}' = incomplete ]; then printf '%s\n' 'installed binary is missing' >&2; fi
                    exit {{{code}}} ;;
                  serve)
                    [ "$*" = 'serve --disable-shell --disable-write --no-session-log' ] || exit 4
                    [ "$(cat "$0.trace")" = version ] || exit 5
                    printf '%s\n' serve >> "$0.trace"
                    IFS= read -r init
                    case "$init" in *'"method":"initialize"'*) ;; *) exit 6 ;; esac
                    printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{}}'
                    IFS= read -r ack
                    case "$ack" in *'"method":"initialized"'*) ;; *) exit 7 ;; esac
                    IFS= read -r models
                    case "$models" in *'"method":"model/list"'*) ;; *) exit 8 ;; esac
                    case '{{{scenario}}}' in
                      models) catalog='{"providerId":"meta","models":[{"providerId":"meta","modelId":"sample","displayLabel":"Fixture","isDefault":true}]}' ;;
                      empty) catalog='{"providerId":"meta","models":[]}' ;;
                      wrong-provider) catalog='{"providerId":"foreign","models":[]}' ;;
                      *) catalog='{"providerId":"meta","models":[{"modelId":"sample"}]}' ;;
                    esac
                    printf '{"jsonrpc":"2.0","id":2,"result":%s}\n' "$catalog"
                    ;;
                esac
                """ + "\n");
            var provider = new ProviderInstanceInfo("muse", ProviderDriverKind.Muse, "Muse", "", false, false, [],
                new(BinaryPath: cli));
            var setup = new ProviderSetup(directory.FullName);
            var detection = await ExecutableFixture.RunAsync(() => setup.DetectAsync(provider, ""));
            Assert.Equal(expectedHealth, detection.Health);
            Assert.Equal(code == 0 ? new[] { "version", "serve" } : new[] { "version" }, File.ReadAllLines(cli + ".trace"));
            Assert.Equal(code == 0 ? "1.2.3-R57.2" : null, detection.Version);
            if (scenario == "models")
                Assert.Equal("sample", Assert.Single(detection.Instance.Models).Id);
            else Assert.Empty(detection.Instance.Models);
            Assert.False(detection.Instance.IsAuthenticated);
            if (scenario == "empty") Assert.Contains("未返回模型", detection.Detail);
            if (scenario == "incomplete") Assert.Contains("尚未安装完成", detection.Detail);
            if (scenario is "malformed" or "wrong-provider") Assert.Contains("无法读取模型目录", detection.Detail);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void MuseCatalogFiltersForeignAndDuplicateEntriesAndKeepsNativeEffort()
    {
        using var json = JsonDocument.Parse("""
            {"providerId":"meta","models":[
              {"modelId":"empty","providerId":"meta","displayLabel":"","isDefault":false,"variants":[]},
              {"modelId":"muse-example","providerId":"meta","displayLabel":"muse-example","isDefault":true,
               "variants":["minimal","invalid","ultra"],"defaultReasoningEffort":"ultra",
               "reasoningEffortVariants":[{"tier":"ultra","description":"Fixture remarks"}]},
              {"modelId":"muse-example","providerId":"meta","displayLabel":"Duplicate","isDefault":false},
              {"modelId":"foreign","providerId":"another","displayLabel":"Foreign","isDefault":false},
              {"modelId":"unknown","providerId":"meta","displayLabel":"Unknown","isDefault":false,"variants":"unknown"}
            ]}
            """);
        var models = Assert.IsAssignableFrom<IReadOnlyList<ModelDescriptor>>(ProviderSetup.ParseMuseModelCatalog(json.RootElement));
        Assert.Equal(["muse-example", "empty", "unknown"], models.Select(model => model.Id));
        Assert.Equal("Muse Example", models[0].Label);
        Assert.Equal(["minimal", "ultra"], models[0].EffortLevels);
        Assert.Equal("ultra", models[0].DefaultEffort);
        Assert.Equal(new("ultra", "Ultra", "Fixture remarks"), models[0].EffortOptions![1]);
        Assert.Empty(models[1].EffortLevels);
        Assert.Equal(["low", "medium", "high", "xhigh", "max"], models[2].EffortLevels);
        Assert.Equal("high", models[2].DefaultEffort);
    }
}
