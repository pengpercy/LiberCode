using System.Diagnostics;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AppImageChildEnvironmentTests
{
    [Fact]
    public void ScrubsOnlyTheMountFromInheritedPathLists()
    {
        var environment = new Dictionary<string, string?>
        {
            ["APPIMAGE"] = "/home/user/LiberCode.AppImage",
            ["APPDIR"] = "/tmp/.mount_Code/",
            ["ARGV0"] = "LiberCode",
            ["OWD"] = "/home/user",
            ["PATH"] = "/tmp/.mount_Code/usr/bin:/usr/bin:/tmp/.mount_Code-helper/bin:/tmp/.mount_Code/../keep",
            ["LD_LIBRARY_PATH"] = "/tmp/.mount_Code/usr/lib;/usr/local/lib:/tmp//.mount_Code/./another",
            ["XDG_DATA_DIRS"] = "/tmp/.mount_Code/usr/share",
            ["GSETTINGS_SCHEMA_DIR"] = "/tmp/.mount_Code/schema:",
            ["HTTPS_PROXY"] = "http://127.0.0.1:8000"
        };

        AppImageChildEnvironment.StripInherited(environment, linux: true);

        Assert.DoesNotContain("APPIMAGE", environment.Keys);
        Assert.DoesNotContain("APPDIR", environment.Keys);
        Assert.DoesNotContain("ARGV0", environment.Keys);
        Assert.DoesNotContain("OWD", environment.Keys);
        Assert.Equal("/usr/bin:/tmp/.mount_Code-helper/bin:/tmp/.mount_Code/../keep", environment["PATH"]);
        Assert.Equal("/usr/local/lib", environment["LD_LIBRARY_PATH"]);
        Assert.DoesNotContain("XDG_DATA_DIRS", environment.Keys);
        Assert.Equal(":", environment["GSETTINGS_SCHEMA_DIR"]);
        Assert.Equal("http://127.0.0.1:8000", environment["HTTPS_PROXY"]);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void LeavesNonAppImageOrNonLinuxEnvironmentIntact(bool linux, bool appImage)
    {
        var environment = new Dictionary<string, string?> { ["PATH"] = "/usr/bin", ["OWD"] = "/own" };
        if (appImage) environment["APPDIR"] = "/usr";
        AppImageChildEnvironment.StripInherited(environment, linux);
        Assert.Equal("/usr/bin", environment["PATH"]);
        Assert.Equal("/own", environment["OWD"]);
    }

    [Fact]
    public void ProviderLaunchScrubsInheritedEnvironmentBeforeExplicitOverrides()
    {
        if (!OperatingSystem.IsLinux()) return;
        var start = new ProcessStartInfo("agent");
        start.Environment.Clear();
        start.Environment["APPDIR"] = "/tmp/.mount_fixture";
        start.Environment["PATH"] = "/tmp/.mount_fixture/usr/bin:/usr/bin";
        start.Environment["LD_LIBRARY_PATH"] = "/tmp/.mount_fixture/usr/lib:/usr/lib";
        start.Environment["HTTPS_PROXY"] = "http://127.0.0.1:8000";
        var launch = new ProviderLaunch("agent", ["probe"], new Dictionary<string, string>
        {
            ["PATH"] = "/opt/explicit:/usr/bin",
            ["HTTPS_PROXY"] = "http://127.0.0.1:9000"
        });

        launch.Apply(start);

        Assert.DoesNotContain("APPDIR", start.Environment.Keys);
        Assert.Equal("/usr/lib", start.Environment["LD_LIBRARY_PATH"]);
        Assert.Equal("/opt/explicit:/usr/bin", start.Environment["PATH"]);
        Assert.Equal("http://127.0.0.1:9000", start.Environment["HTTPS_PROXY"]);
        Assert.Equal("probe", Assert.Single(start.ArgumentList));
    }
}
