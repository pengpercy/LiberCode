using LiberCode.Core.Processes;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderInstanceEnvironmentProjectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppImageScrubKeepsTheWorkingDirectorySlotAndIndependentValues(bool includeConfiguredValue)
    {
        const string root = "/tmp/.mount_fixture";
        const string libraries = "/home/fixture/lib:/home/fixture/.local/lib";
        var fixture = new Dictionary<string, string?>
        {
            ["APPIMAGE"] = "/home/fixture/Fixture.AppImage",
            ["APPDIR"] = root,
            ["ARGV0"] = "/home/fixture/Fixture.AppImage",
            ["OWD"] = "/home/fixture",
            ["PATH"] = $"{root}:{root}/usr/sbin::/usr/bin",
            ["LD_LIBRARY_PATH"] = $"{root}/usr/lib;{libraries}",
            ["XDG_DATA_DIRS"] = $"{root}/usr/share/:/usr/share",
            ["GSETTINGS_SCHEMA_DIR"] = $"{root}/usr/share/glib-2.0/schemas",
        };
        if (includeConfiguredValue) fixture["SYNTHETIC_VALUE"] = "~/literal";
        // Supplying the platform flag and dictionary avoids real process
        // environment access; this exercises only the static map transform.
        AppImageChildEnvironment.StripInherited(fixture, linux: true);
        Assert.Equal(":/usr/bin", fixture["PATH"]);
        Assert.Equal(libraries, fixture["LD_LIBRARY_PATH"]);
        Assert.Equal("/usr/share", fixture["XDG_DATA_DIRS"]);
        Assert.Equal(includeConfiguredValue ? 4 : 3, fixture.Count);
        if (includeConfiguredValue) Assert.Equal("~/literal", fixture["SYNTHETIC_VALUE"]);
    }
}
