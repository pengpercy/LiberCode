using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpRegistryWindowsDistributionTests
{
    [Fact]
    public void CatalogRetainsTheExactWindowsTargetAndPinnedPackageVariant()
    {
        using var index = JsonDocument.Parse("""
            {"agents":[{"id":"fixture","name":"Fixture","version":"1.2.3","distribution":{
              "binary":{
                "windows-aarch64":{"archive":"https://fixture.invalid/arm64.zip","cmd":"./bin/arm64.exe","args":["acp"]},
                "windows-x86_64":{"archive":"https://fixture.invalid/x64.zip","cmd":"./bin/x64.exe","args":["acp"]}
              },
              "npx":{"package":"@fixture/agent@1.2.3","args":["--stdio"]}
            }}]}
            """);
        var agent = Assert.Single(ProviderSetup.ParseRegistry(index.RootElement, "windows-aarch64"));
        Assert.Equal(new[] { "binary", "npx" }, agent.Distributions.Select(item => item.Kind));
        Assert.Equal("./bin/arm64.exe", agent.Distributions[0].Command);
        Assert.Equal("acp", Assert.Single(agent.Distributions[0].Arguments));
        Assert.Equal("@fixture/agent@1.2.3", agent.Distributions[1].Package);
        Assert.Equal("--stdio", Assert.Single(agent.Distributions[1].Arguments));
        var unsupported = Assert.Single(ProviderSetup.ParseRegistry(index.RootElement, "darwin-aarch64"));
        Assert.Equal("npx", Assert.Single(unsupported.Distributions).Kind);
    }
}
