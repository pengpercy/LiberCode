using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeHomebrewMaintenanceBoundaryTests
{
    [Theory]
    [InlineData("/usr/local/Caskroom/codex/0.148.0/codex", true, "/usr/local")]
    [InlineData("/opt/homebrew/Cellar/codex/0.148.0/bin/codex", false, "/opt/homebrew")]
    public void ResolvedCodexOwnerSelectsOnlyItsOwnCatalogVersion(string resolvedExecutable, bool cask, string prefix)
    {
        var owner = ProviderSetup.ResolveHomebrewModelChannel(ProviderDriverKind.Codex, resolvedExecutable);
        Assert.Equal((prefix, "codex"), owner!.Value);
        const string fixture = """
            {
              "casks": [{"token":"other","version":"9.9.9"},{"token":"codex","version":"0.148.0,build"}],
              "formulae": [
                {"name":"other","versions":{"stable":"9.9.9"}},
                {"name":"codex","versions":{"stable":"0.147.0","head":"0.200.0"}}
              ]
            }
            """;
        Assert.Equal(cask ? new Version(0, 148, 0) : new Version(0, 147, 0),
            ProviderSetup.ParseHomebrewChannelVersion(fixture, owner.Value.Package, cask));
        Assert.Null(ProviderSetup.ParseHomebrewChannelVersion("not json", owner.Value.Package, cask));
    }
}
