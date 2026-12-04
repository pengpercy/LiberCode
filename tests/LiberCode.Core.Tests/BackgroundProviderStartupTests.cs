using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class BackgroundProviderStartupTests
{
    [Fact]
    public void MiseOfflineIsOptInAndNeverForwardsToSsh()
    {
        var launch = new ProviderLaunch("test-cli", [], new Dictionary<string, string>
        {
            ["MISE_OFFLINE"] = "0",
            ["HTTPS_PROXY"] = "http://fixture.invalid"
        });
        var background = Assert.IsType<ProviderLaunch>(ProviderSetup.PrepareProbeLaunch(launch, true));
        Assert.Equal("1", background.Environment["MISE_OFFLINE"]);
        Assert.Equal("http://fixture.invalid", background.Environment["HTTPS_PROXY"]);
        Assert.Equal("0", launch.Environment["MISE_OFFLINE"]);
        Assert.Same(launch, ProviderSetup.PrepareProbeLaunch(launch, false));
        var remote = launch with { Remote = new("fixture.invalid", "/home/fixture") };
        Assert.Same(remote, ProviderSetup.PrepareProbeLaunch(remote, true));
    }
}
