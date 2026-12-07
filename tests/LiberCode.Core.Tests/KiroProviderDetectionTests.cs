using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class KiroProviderDetectionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-kiro-probe-");

    [Theory]
    [InlineData("opaque-success", ProviderHealth.Ready, "2.32.0", true)]
    [InlineData("no-version-output", ProviderHealth.Ready, null, true)]
    [InlineData("signed-out", ProviderHealth.SignedOut, "2.32.0", false)]
    [InlineData("transient", ProviderHealth.InstalledWithUncheckedLogin, "2.32.0", false)]
    [InlineData("version-failed", ProviderHealth.Unverified, null, false)]
    [InlineData("bad-catalog", ProviderHealth.Ready, "2.32.0", true)]
    [InlineData("empty-catalog", ProviderHealth.Ready, "2.32.0", true)]
    [InlineData("named-default", ProviderHealth.Ready, "2.32.0", true)]
    public async Task DetectSeparatesLocalVersionAccountAndOptionalModelCatalog(string scenario, ProviderHealth expected,
        string? expectedVersion, bool readModels)
    {
        if (OperatingSystem.IsWindows()) return;
        var cli = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "kiro-cli"), $$$"""
            #!/bin/sh
            [ "$MISE_OFFLINE" = '1' ] || exit 10
            scenario='{{{scenario}}}'
            printf '%s\n' "$*" >> "$0.calls"
            case "$*" in
              --version)
                if [ "$scenario" != 'no-version-output' ]; then echo 'kiro-cli v2.32.0' >&2; fi
                [ "$scenario" != 'version-failed' ] || exit 2 ;;
              'whoami --format json')
                case "$scenario" in
                  signed-out) echo '{"account":null}'; exit 1 ;;
                  transient) echo 'Login required to request an account endpoint' >&2; exit 1 ;;
                  opaque-success) echo 'vendor profile has not logged in to the optional portal' >&2; echo 'new identity shape' ;;
                  *) printf '%s\n' '{"accountType":"IdentityCenter"}' 'Profile: fixture' ;;
                esac ;;
              'chat --list-models --format json')
                case "$scenario" in
                  bad-catalog) echo '{"models":[{"model_id":"real-looking"},{"model_name":"no id"}]}' ;;
                  empty-catalog) echo '{"default_model":"unverified","models":[]}' ;;
                  named-default) echo '{"default_model":"chosen","models":[{"model_id":"first"},{"model_id":"chosen","model_name":"Named default"},{"model_id":"last"}]}' ;;
                  *) echo '{"models":[{"model_id":"auto","model_name":"Automatic"},{"model_id":"named"}]}' ;;
                esac ;;
              *) exit 11 ;;
            esac
            """ + "\n");

        var provider = new ProviderInstanceInfo("kiro", ProviderDriverKind.Kiro, "Kiro", "", false, false, [],
            new(BinaryPath: cli, LaunchArguments: "--not-a-probe-argument"));
        var setup = new ProviderSetup(_root.FullName);
        var result = await ExecutableFixture.RunAsync(() => setup.DetectAsync(provider, ""));
        Assert.Equal(expected, result.Health);
        Assert.Equal(expectedVersion, result.Version);
        Assert.True(result.Instance.IsAvailable);
        Assert.Equal(expected == ProviderHealth.Ready, result.Instance.IsAuthenticated);
        var calls = File.ReadAllLines(cli + ".calls");
        Assert.Equal("--version", calls[0]);
        Assert.Equal(expected == ProviderHealth.Unverified ? 1 : readModels ? 3 : 2, calls.Length);
        if (calls.Length > 1) Assert.Equal("whoami --format json", calls[1]);
        if (readModels) Assert.Equal("chat --list-models --format json", calls[2]);
        if (expected == ProviderHealth.Ready)
        {
            var model = Assert.Single(result.Instance.Models, m => m.Id == "default");
            Assert.Empty(model.EffortLevels);
            if (scenario is "bad-catalog" or "empty-catalog")
            {
                Assert.Single(result.Instance.Models);
                Assert.Equal("auto", Assert.Single(model.Aliases!));
            }
            if (scenario == "named-default")
            {
                Assert.Equal("Named default", model.Label);
                Assert.Equal("chosen", Assert.Single(model.Aliases!));
                Assert.Equal(["first", "default", "last"], result.Instance.Models.Select(m => m.Id));
            }
        }
        else Assert.Empty(result.Instance.Models);
        if (scenario == "transient") Assert.Contains("`kiro-cli whoami`", result.Detail);
        if (scenario == "signed-out") Assert.Contains("`kiro-cli login`", result.Detail);
        if (scenario == "version-failed") Assert.Contains("运行失败", result.Detail);
    }

    [Fact]
    public async Task MissingKiroExecutableUsesSpecificT3Hint()
    {
        var provider = new ProviderInstanceInfo("kiro", ProviderDriverKind.Kiro, "Kiro", "", false, false, [],
            new(BinaryPath: Path.Combine(_root.FullName, "missing-kiro")));
        var result = await new ProviderSetup(_root.FullName).DetectAsync(provider, "");
        Assert.Equal(ProviderHealth.Missing, result.Health);
        Assert.False(result.Instance.IsAvailable);
        Assert.Contains("`kiro-cli`", result.Detail);
    }

    [Fact]
    public async Task SlowOptionalCatalogDoesNotEraseConfirmedSignIn()
    {
        if (OperatingSystem.IsWindows()) return;
        var cli = await ExecutableFixture.WriteAsync(Path.Combine(_root.FullName, "kiro-cli"), """
            #!/bin/sh
            case "$*" in
              --version) printf '%s\n' 'kiro-cli 2.32.0' ;;
              'whoami --format json') printf '%s\n' '{}' ;;
              'chat --list-models --format json') exec /bin/sleep 20 ;;
              *) exit 1 ;;
            esac
            """ + "\n");
        var provider = new ProviderInstanceInfo("kiro", ProviderDriverKind.Kiro, "Kiro", "", false, false, [],
            new(BinaryPath: cli));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var result = await new ProviderSetup(_root.FullName).DetectAsync(provider, "", deadline.Token);
        Assert.Equal(ProviderHealth.Ready, result.Health);
        Assert.True(result.Instance.IsAuthenticated);
        Assert.Equal("default", Assert.Single(result.Instance.Models).Id);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
