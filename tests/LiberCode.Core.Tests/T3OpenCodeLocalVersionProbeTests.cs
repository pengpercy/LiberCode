using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeLocalVersionProbeTests
{
    [Theory]
    [InlineData("1.18.32", "1.18.32")]
    [InlineData("opencode v2.0.18", "2.0.18")]
    [InlineData("opencode dev build", null)]
    public async Task RecordedOutputReportsVersionFromTheConfiguredLocalProbe(string output, string? version)
    {
        if (OperatingSystem.IsWindows()) return;
        var (result, calls) = await ProbeAsync($"printf '%s\\n' '{output}'");
        Assert.Equal(ProviderHealth.Ready, result.Health);
        Assert.Contains(result.Instance.Models, item => item.Id == "fixture/model");
        Assert.Equal(version, result.Version);
        Assert.Equal(new[] { "auth list", "models", "--version" }, calls);
    }

    [Theory]
    [InlineData("1.18.32\n", "v1", "1.18.32")]
    [InlineData("opencode v2.0.18\n", "v2", "2.0.18")]
    [InlineData("opencode dev build\n", null, null)]
    public void RecordedVersionFamilyMatchesFrozenClassification(string output, string? family, string? version)
    {
        var classified = ProviderSetup.ClassifyLocalOpenCodeVersion(output);
        Assert.Equal(family, classified?.Generation);
        Assert.Equal(version, classified?.Version);
    }

    [Theory]
    [InlineData("printf '%s\\n' 'opencode v2.0.18'; exit 3")]
    [InlineData("/bin/sleep 5; printf '%s\\n' 'opencode v2.0.18'; printf '%s\\n' 'version completed' >>\"${0%/*}/commands\"")]
    public async Task OptionalVersionFailureKeepsTheReadyCatalog(string command)
    {
        if (OperatingSystem.IsWindows()) return;
        var (result, calls) = await ProbeAsync(command);
        Assert.Equal(ProviderHealth.Ready, result.Health);
        Assert.Contains(result.Instance.Models, item => item.Id == "fixture/model");
        Assert.Null(result.Version);
        Assert.Equal(new[] { "auth list", "models", "--version" }, calls);
    }

    private static async Task<(ProviderDetection, string[])> ProbeAsync(string versionCommand)
    {
        var root = Directory.CreateTempSubdirectory("libercode-opencode-version-");
        try
        {
            var executable = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "fixture-opencode"), $$"""
                #!/bin/sh
                printf '%s\n' "$*" >>"${0%/*}/commands"
                case "$*" in
                    'auth list') printf '%s\n' '1 credential';;
                    'models') printf '%s\n' 'fixture/model';;
                    '--version') {{versionCommand}};;
                    *) exit 4;;
                esac
                """);
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(x => x.Driver == ProviderDriverKind.OpenCode) with
            {
                Configuration = new(BinaryPath: executable)
            };
            var result = await ExecutableFixture.RunAsync(() => new ProviderSetup(root.FullName).DetectAsync(instance, ""));
            Assert.Equal(executable, result.Executable);
            return (result, await File.ReadAllLinesAsync(Path.Combine(root.FullName, "commands")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
