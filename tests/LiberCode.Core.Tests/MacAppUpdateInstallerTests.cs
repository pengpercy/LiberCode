using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MacAppUpdateInstallerTests
{
    [Fact]
    public void OnlyTheInstalledBundleAndExpectedArchitectureAreEligible()
    {
        using var fixture = new Fixture();
        var home = fixture.Directory;
        var executable = Path.Combine(home, "Applications", "LiberCode.app", "Contents", "MacOS", "LiberCode");
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "");
        Assert.Equal(Path.Combine(home, "Applications", "LiberCode.app"), MacAppUpdateInstaller.FindInstalledTarget(executable, home));
        Assert.Null(MacAppUpdateInstaller.FindInstalledTarget(executable, "/somewhere-else"));
        Assert.Null(MacAppUpdateInstaller.FindInstalledTarget(executable + ".old", home));
        byte[] arm = [0xcf, 0xfa, 0xed, 0xfe, 0x0c, 0, 0, 1];
        Assert.True(MacAppUpdateInstaller.MatchesThinMachO(arm, Architecture.Arm64));
        Assert.False(MacAppUpdateInstaller.MatchesThinMachO(arm, Architecture.X64));
        Assert.False(MacAppUpdateInstaller.MatchesThinMachO(arm[..4], Architecture.Arm64));
        Assert.Equal("ABC12DE345", MacAppUpdateInstaller.ReadDeveloperTeam(
            "Authority=Developer ID Application: Example\nTeamIdentifier=ABC12DE345\n"));
        Assert.Null(MacAppUpdateInstaller.ReadDeveloperTeam("TeamIdentifier=ABC12DE345"));
        Assert.Null(MacAppUpdateInstaller.ReadDeveloperTeam("Authority=Developer ID Application: Example\nTeamIdentifier=not valid!"));
    }

    [Fact]
    public async Task ANewSessionAndDownloadRetryReuseOnlyVerifiedBytes()
    {
        using var fixture = new Fixture();
        byte[] body = [1, 2, 3, 4];
        const string version = "1.2.3";
        const string filename = "LiberCode_1.2.3.osx-arm64.dmg";
        var asset = new GitHubReleaseAssetDto(filename,
            $"https://github.com/pengpercy/LiberCode/releases/download/v{version}/{filename}", body.Length,
            "sha256:" + Convert.ToHexString(SHA256.HashData(body)));
        var update = new AvailableUpdate(new Version(version), "v" + version, "", "", asset);
        using (var first = new UpdateService(new FixtureHttp(body)))
            await first.GetOrDownloadOfficialAssetAsync(update, fixture.Directory);
        var handler = new FixtureHttp(body);
        using var reopened = new UpdateService(handler);
        var path = await reopened.GetOrDownloadOfficialAssetAsync(update, fixture.Directory);
        Assert.Equal(0, handler.Requests);
        Assert.Equal(body, await File.ReadAllBytesAsync(path));

        await File.WriteAllBytesAsync(path, [4, 3, 2, 1]);
        Assert.Null(await UpdateService.FindVerifiedCachedAssetAsync(update, fixture.Directory));
        Assert.Equal(path, await reopened.GetOrDownloadOfficialAssetAsync(update, fixture.Directory));
        Assert.Equal(1, handler.Requests);
        Assert.Equal(body, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData(false, false, false, 1)]
    [InlineData(true, true, false, 1)]
    [InlineData(true, false, true, 1)]
    [InlineData(true, false, false, 0)]
    public async Task HandoffUsesApprovedStagingAndRollsBackWhenRelaunchFails(
        bool approved, bool rejectStaged, bool failLaunchingNew, int exit)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var target = Path.Combine(fixture.Directory, "Installed 'App'.app");
        var transaction = Path.Combine(fixture.Directory, "transaction");
        var staged = Path.Combine(transaction, "new.app");
        WriteBundle(target, "1.0.0");
        WriteBundle(staged, rejectStaged ? "0.1.0" : "1.2.3");
        var launches = Path.Combine(fixture.Directory, "launches");
        var codesign = WriteTool("codesign", "exit 0");
        var plist = WriteTool("plist", "cat \"$3\"");
        var open = WriteTool("open", """
            version=$(cat "$2/Contents/Info.plist")
            printf '%s\n' "$version" >> "$FIXTURE_LAUNCHES"
            [ "$FAIL_NEW" != 1 ] || [ "$version" != 1.2.3 ]
            """);
        var script = Path.Combine(transaction, "apply.sh");
        File.WriteAllText(script, MacAppUpdateInstaller.SwapScript);
        if (approved) File.WriteAllText(Path.Combine(transaction, "approved"), "");
        var processStart = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        processStart.Environment["FIXTURE_LAUNCHES"] = launches;
        processStart.Environment["FAIL_NEW"] = failLaunchingNew ? "1" : "0";
        foreach (var arg in new[] { script, transaction, target, "2147483647", "fixture-requirement", "1.0.0", "1.2.3",
                     open, codesign, plist }) processStart.ArgumentList.Add(arg);
        using var process = Process.Start(processStart)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(exit, process.ExitCode);
        Assert.Equal(exit == 0 ? "1.2.3" : "1.0.0",
            File.ReadAllText(Path.Combine(target, "Contents", "Info.plist")));
        Assert.Equal(!approved, System.IO.Directory.Exists(transaction));
        Assert.Equal(!approved ? [] : failLaunchingNew ? ["1.2.3", "1.0.0"] : exit == 0 ? ["1.2.3"] : ["1.0.0"],
            File.Exists(launches) ? File.ReadAllLines(launches) : []);

        string WriteTool(string name, string command)
        {
            var path = Path.Combine(fixture.Directory, name);
            File.WriteAllText(path, "#!/bin/sh\n" + command + "\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return path;
        }

        static void WriteBundle(string app, string version)
        {
            System.IO.Directory.CreateDirectory(Path.Combine(app, "Contents"));
            File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"), version);
        }
    }

    private sealed class FixtureHttp(byte[] body) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("libercode-updater-tests-").FullName;
        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
