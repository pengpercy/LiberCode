using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class KiroFxStartupTests
{
    [Theory]
    [InlineData("modern", ProviderHealth.Ready, "version\nwhoami\nmodels")]
    [InlineData("legacy", ProviderHealth.Ready, "version\nwhoami\nmodels")]
    [InlineData("signed-out", ProviderHealth.SignedOut, "version\nwhoami")]
    [InlineData("version-failed", ProviderHealth.Unverified, "version")]
    [InlineData("catalog-failed", ProviderHealth.Ready, "version\nwhoami\nmodels")]
    public async Task KiroChecksVersionAndAuthBeforeEnumeratingModels(string scenario, ProviderHealth expected, string trace)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-kiro-startup-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "kiro"), $$$"""
                #!/bin/sh
                scenario='{{{scenario}}}'
                case "$*" in
                  --version)
                    printf '%s\n' version >> "$0.trace"
                    [ "$scenario" != 'version-failed' ] || exit 2
                    printf '%s\n' 'kiro-cli 2.32.0' ;;
                  'whoami --format json')
                    printf '%s\n' whoami >> "$0.trace"
                    case "$scenario" in
                      signed-out) printf '%s\n' '{"account":null}'; exit 1 ;;
                      legacy) printf '%s\n' '{"account":{"email":"fixture@example.invalid"}}' ;;
                      *) printf '%s\n' '{"accountType":"IdentityCenter","email":"fixture@example.invalid"}' 'Profile: fixture' ;;
                    esac ;;
                  'chat --list-models --format json')
                    printf '%s\n' models >> "$0.trace"
                    [ "$scenario" != 'catalog-failed' ] || exit 2
                    printf '%s\n' '{"default_model":"named","models":[{"model_id":"named","model_name":"Named default"},{"model_id":"other"}]}' ;;
                  *) exit 9 ;;
                esac
                """ + "\n");
            var result = await DetectAsync(directory, cli, ProviderDriverKind.Kiro);
            Assert.Equal(expected, result.Health);
            Assert.Equal(trace.Split('\n'), File.ReadAllLines(cli + ".trace"));
            if (expected != ProviderHealth.Ready) { Assert.Empty(result.Instance.Models); return; }
            var fallback = Assert.Single(result.Instance.Models, model => model.Id == "default");
            Assert.Equal(scenario == "catalog-failed" ? "Kiro default" : "Named default", fallback.Label);
            Assert.Equal(scenario == "catalog-failed" ? "auto" : "named", Assert.Single(fallback.Aliases!));
            if (scenario != "catalog-failed") Assert.Contains(result.Instance.Models, model => model.Id == "other");
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true, ProviderHealth.Ready)]
    [InlineData(false, ProviderHealth.Unverified)]
    public async Task FxDoesNotProbeAccountWithoutSuccessfulVersionPreflight(bool version, ProviderHealth expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("libercode-fx-startup-");
        try
        {
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(directory.FullName, "fx"), $$$"""
                #!/bin/sh
                case "$*" in
                  --version) printf '%s\n' version > "$0.trace"; exit {{{(version ? 0 : 1)}}} ;;
                  'status --json')
                    printf 'status:%s\n' "${FX_PROVIDER:-default}" >> "$0.trace"
                    printf '%s\n' '{"auth":"configured","model":"fixture"}' ;;
                  *) exit 9 ;;
                esac
                """ + "\n");
            var result = await DetectAsync(directory, cli, ProviderDriverKind.Fx);
            Assert.Equal(expected, result.Health);
            var calls = File.ReadAllLines(cli + ".trace");
            Assert.Equal("version", calls[0]);
            if (version)
            {
                Assert.Equal("status:default", calls[1]);
                Assert.All(new[] { "status:gateway", "status:codex", "status:grok" }, call => Assert.Contains(call, calls));
            }
            else Assert.Single(calls);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Task<ProviderDetection> DetectAsync(DirectoryInfo directory, string cli, ProviderDriverKind kind) =>
        ExecutableFixture.RunAsync(() => new ProviderSetup(directory.FullName).DetectAsync(
            new ProviderInstanceInfo("fixture", kind, "Fixture", "", false, false, [], new(BinaryPath: cli)), ""));
}
