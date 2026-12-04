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
    [InlineData(0, ProviderHealth.ReadyWithUnknownLogin)]
    [InlineData(12, ProviderHealth.Unverified)]
    public async Task MuseProbeChecksVersionBeforeReadOnlyMsp(int code, ProviderHealth expectedHealth)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-muse-startup-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "muse"), $$$"""
                #!/bin/sh
                [ "$MUSE_NO_AUTO_UPDATE" = "1" ] || exit 3
                case "$1" in
                  --version)
                    printf '%s\n' version > "$0.trace"
                    printf '%s\n' 'muse 1.2.3'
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
                    printf '%s\n' '{"jsonrpc":"2.0","id":2,"result":{"models":[{"modelId":"sample","displayLabel":"Fixture"}]}}'
                    ;;
                esac
                """ + "\n");
            var provider = new ProviderInstanceInfo("muse", ProviderDriverKind.Muse, "Muse", "", false, false, [],
                new(BinaryPath: cli));
            var setup = new ProviderSetup(directory.FullName);
            var detection = await ExecutableFixture.RunAsync(() => setup.DetectAsync(provider, ""));
            Assert.Equal(expectedHealth, detection.Health);
            Assert.Equal(code == 0 ? new[] { "version", "serve" } : new[] { "version" }, File.ReadAllLines(cli + ".trace"));
            if (code == 0) Assert.Equal("sample", Assert.Single(detection.Instance.Models).Id);
            else Assert.Empty(detection.Instance.Models);
            Assert.False(detection.Instance.IsAuthenticated);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, ProviderHealth.Ready)]
    [InlineData(false, ProviderHealth.Unverified)]
    public async Task PiProbeIsOfflineNonTrustingAndReadsStatusBeforeCatalog(bool success, ProviderHealth expectedHealth)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-pi-startup-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "pi"), $$$"""
                #!/bin/sh
                [ "$*" = '--mode rpc --no-session --no-approve --offline' ] || exit 3
                IFS= read -r state
                case "$state" in *'"id":"1","type":"get_state"'*) ;; *) exit 4 ;; esac
                printf '%s\n' '{"id":"1","type":"response","command":"get_state","success":{{{(success ? "true" : "false")}}},"data":{}}'
                if IFS= read -r catalog; then
                  case "$catalog" in *'"id":"2","type":"get_available_models"'*) ;; *) exit 5 ;; esac
                  printf '%s\n' '{"id":"2","type":"response","command":"get_available_models","success":true,"data":{"models":[{"provider":"test","id":"model","name":"Fixture"}]}}'
                fi
                """ + "\n");
            var provider = new ProviderInstanceInfo("pi", ProviderDriverKind.Pi, "Pi", "", false, false, [],
                new(BinaryPath: cli));
            var setup = new ProviderSetup(directory.FullName);
            var detection = await ExecutableFixture.RunAsync(() => setup.DetectAsync(provider, ""));
            Assert.Equal(expectedHealth, detection.Health);
            if (success) Assert.Equal("test/model", Assert.Single(detection.Instance.Models).Id);
            else Assert.Empty(detection.Instance.Models);

            var invalid = provider with { Configuration = provider.Configuration! with { LaunchArguments = "--approve" } };
            Assert.Equal(ProviderHealth.Misconfigured, (await setup.DetectAsync(invalid, "")).Health);
        }
        finally { directory.Delete(recursive: true); }
    }
}
