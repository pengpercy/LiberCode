using System.Diagnostics;
using LiberCode.Core.Processes;
using LiberCode.Core.Terminal;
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

    [Fact]
    public void RemovesStaleLiberCodeAppImagePathWithoutTouchingUnrelatedDirectories()
    {
        var environment = new Dictionary<string, string?>
        {
            ["APPIMAGE"] = "/home/user/LiberCode-0.1.40.AppImage",
            ["APPDIR"] = "/tmp/.mount_LiberCA1b2c3/",
            ["PATH"] = "/tmp/.mount_LiberCA1b2c3/usr/bin:/tmp//.mount_LiberCd4E5f6/./usr/bin:/usr/bin:" +
                "/tmp/.mount_OtheraBC123/usr/bin:/tmp/.mount_LiberCd4E5f6-tools/bin:" +
                "/opt/.mount_LiberCd4E5f6/usr/bin:/tmp/.mount_LiberCd4E5f6/../keep"
        };

        AppImageChildEnvironment.StripInherited(environment, linux: true);

        Assert.True(environment["PATH"] == "/usr/bin:/tmp/.mount_OtheraBC123/usr/bin:" +
            "/tmp/.mount_LiberCd4E5f6-tools/bin:/opt/.mount_LiberCd4E5f6/usr/bin:/tmp/.mount_LiberCd4E5f6/../keep",
            "PATH must exclude the active and stale LiberCode mounts, retaining neighbors and unrelated AppImages.");

        environment["APPDIR"] = "/opt/development";
        environment["PATH"] = "/tmp/.mount_LiberCd4E5f6/bin:/opt/development/bin:/usr/bin";
        AppImageChildEnvironment.StripInherited(environment, linux: true);
        Assert.Equal("/tmp/.mount_LiberCd4E5f6/bin:/usr/bin", environment["PATH"]);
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
    public void NormalLinuxTerminalStartInfoScrubsInheritedAppImageRuntimeOnly()
    {
        if (!OperatingSystem.IsLinux()) return;
        var start = new ProcessStartInfo("/usr/bin/script");
        start.Environment.Clear();
        const string mount = "/tmp/.mount_fixture";
        start.Environment["APPIMAGE"] = "/fixture/LiberCode.AppImage";
        start.Environment["APPDIR"] = mount;
        start.Environment["ARGV0"] = "/fixture/LiberCode.AppImage";
        start.Environment["OWD"] = "/fixture/workspace";
        start.Environment["PATH"] = $"{mount}/usr/bin:{mount}:/usr/bin:{mount}-neighbor/bin";
        start.Environment["LD_LIBRARY_PATH"] = $"{mount}/usr/lib:/fixture/user/lib";
        start.Environment["XDG_DATA_DIRS"] = $"{mount}/usr/share:/usr/share";
        start.Environment["GSETTINGS_SCHEMA_DIR"] = $"{mount}/usr/share/glib-2.0/schemas";
        start.Environment["FIXTURE_KEEP"] = "preserved";

        InteractivePtySession.ApplyTerminalEnvironment(start, cols: 110, rows: 32);

        foreach (var key in new[] { "APPIMAGE", "APPDIR", "ARGV0", "OWD", "GSETTINGS_SCHEMA_DIR" })
            Assert.DoesNotContain(key, start.Environment.Keys);
        Assert.Equal($"/usr/bin:{mount}-neighbor/bin", start.Environment["PATH"]);
        Assert.Equal("/fixture/user/lib", start.Environment["LD_LIBRARY_PATH"]);
        Assert.Equal("/usr/share", start.Environment["XDG_DATA_DIRS"]);
        Assert.Equal("preserved", start.Environment["FIXTURE_KEEP"]);
        Assert.Equal("xterm-256color", start.Environment["TERM"]);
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
