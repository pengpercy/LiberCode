using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AntigravityVersionStatusTests
{
    [Theory]
    [InlineData("1.4.5", true)]
    [InlineData("1.5.0", true)]
    [InlineData("1.5.1", false)]
    [InlineData("unknown", false)]
    public void OnlyKnownRestrictedAntigravityVersionsGetTheIncompatibleStatus(string reportedVersion, bool restricted)
        => Assert.Equal(restricted, ProviderSetup.AntigravityVersionIsRestricted(reportedVersion));
}
