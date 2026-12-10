using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ReadinessProbeVersionTextTests
{
    // T3 snapshotProbe.test.ts:62 accepts a v-prefix. The native readiness
    // path shown here consumes Codex compatibility text, not a generic CLI.
    [Theory]
    [InlineData("v22.19.0", "22.19.0")]
    [InlineData("codex-cli v2.0.3", "2.0.3")]
    public void CodexCompatibilityProbeAcceptsStableVersionWithVPrefix(string raw, string expected)
    {
        Assert.Equal(System.Version.Parse(expected),
            ProviderSetup.ParseCliModelCompatibilityVersion(ProviderDriverKind.Codex, raw));
    }
}
