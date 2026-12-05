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
    }

    private const string OldHash = "0123456789ab0123456789ab0123456789ab0123";
    private const string NewHash = "9876543210ab9876543210ab9876543210ab9876";
    private const string TestTeam = "ABC12DE345";

    [Fact]
    public void AdHocUsesPinnedCodeHashAndCannotReplaceADeveloperIdInstallation()
    {
        var adhoc = MacAppUpdateInstaller.ReadBundleSignature(
            $"Identifier=dev.libercode.app\nSignature=adhoc\nTeamIdentifier=not set\nCDHash={OldHash}\n");
        var signed = MacAppUpdateInstaller.ReadBundleSignature(
            $"Identifier=dev.libercode.app\nAuthority=Developer ID Application: Example\nTeamIdentifier={TestTeam}\nCDHash={NewHash}\n");
        Assert.NotNull(adhoc);
        Assert.NotNull(signed);
        Assert.Null(adhoc.Value.DeveloperTeam);
        Assert.Equal(TestTeam, signed.Value.DeveloperTeam);
        Assert.True(MacAppUpdateInstaller.CanReplaceSignature(adhoc.Value, new(NewHash, null)));
        Assert.True(MacAppUpdateInstaller.CanReplaceSignature(adhoc.Value, signed.Value));
        Assert.True(MacAppUpdateInstaller.CanReplaceSignature(signed.Value, new(OldHash, TestTeam)));
        Assert.False(MacAppUpdateInstaller.CanReplaceSignature(signed.Value, adhoc.Value));
        Assert.False(MacAppUpdateInstaller.CanReplaceSignature(signed.Value, new(OldHash, "ZYX12BA345")));
        Assert.Equal($"=identifier \"dev.libercode.app\" and cdhash H\"{OldHash}\"", MacAppUpdateInstaller.CreateBundleRequirement(adhoc.Value));
        Assert.Equal($"=identifier \"dev.libercode.app\" and cdhash H\"{NewHash}\" and anchor apple generic and certificate leaf[subject.OU] = \"{TestTeam}\"",
            MacAppUpdateInstaller.CreateBundleRequirement(signed.Value));
    }

    [Theory]
    [InlineData("com.other.app", "Signature=adhoc", OldHash)]
    [InlineData("dev.libercode.app", "", OldHash)]
    [InlineData("dev.libercode.app", "Signature=adhoc", "not-a-hash")]
    [InlineData("dev.libercode.app", "Signature=adhoc", OldHash + "\nCDHash=" + NewHash)]
    [InlineData("dev.libercode.app", "Signature=adhoc\nTeamIdentifier=ABC12DE345", OldHash)]
    public void UnexpectedSignatureMetadataIsNotTrusted(string id, string signature, string hash)
    {
        Assert.Null(MacAppUpdateInstaller.ReadBundleSignature($"Identifier={id}\n{signature}\nCDHash={hash}"));
    }

    [Fact]
    public void InPlaceAcceptsOnlyOfficialVersionAndArchitectureSpecificDmgWithDigest()
    {
        const string version = "1.2.3";
        const string name = "LiberCode_1.2.3.osx-x64.dmg";
        var hash = SHA256.HashData([1, 2, 3]);
        var asset = new GitHubReleaseAssetDto(name,
            $"https://github.com/pengpercy/LiberCode/releases/download/v{version}/{name}", 3, "sha256:" + Convert.ToHexString(hash));
        var update = new AvailableUpdate(new Version(version), "v" + version, "", "", asset);
        Assert.True(MacAppUpdateInstaller.TryGetOfficialMacDmg(update, Architecture.X64, out var digest));
        Assert.Equal(hash, digest);
        Assert.False(MacAppUpdateInstaller.TryGetOfficialMacDmg(update, Architecture.Arm64, out _));
        Assert.False(MacAppUpdateInstaller.TryGetOfficialMacDmg(update with { TagName = "v2.0.0" }, Architecture.X64, out _));
        Assert.False(MacAppUpdateInstaller.TryGetOfficialMacDmg(update with { MatchedAsset = asset with { Digest = null } }, Architecture.X64, out _));
        Assert.False(MacAppUpdateInstaller.TryGetOfficialMacDmg(update with { MatchedAsset = asset with
        {
            DownloadUrl = asset.DownloadUrl.Replace("pengpercy", "other")
        } }, Architecture.X64, out _));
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
    [InlineData(false, false, false, false, false, 1)]
    [InlineData(true, true, false, false, false, 1)]
    [InlineData(true, false, false, true, false, 1)]
    [InlineData(true, false, true, false, false, 1)]
    [InlineData(true, false, false, false, false, 0)]
    [InlineData(true, false, false, false, true, 0)]
    public async Task HandoffUsesApprovedStagingAndRollsBackWhenRelaunchFails(
        bool approved, bool rejectStaged, bool failLaunchingNew, bool tamperAfterStaging, bool signed, int exit)
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var target = Path.Combine(fixture.Directory, "Installed 'App'.app");
        var transaction = Path.Combine(fixture.Directory, "transaction");
        var staged = Path.Combine(transaction, "new.app");
        WriteBundle(target, "1.0.0");
        WriteBundle(staged, rejectStaged ? "0.1.0" : "1.2.3");
        File.WriteAllText(Path.Combine(target, "hash"), OldHash);
        File.WriteAllText(Path.Combine(staged, "hash"), tamperAfterStaging ? OldHash : NewHash);
        var launches = Path.Combine(fixture.Directory, "launches");
        // Model codesign's deep check and the separate inline exact-hash requirement.
        var codesign = WriteTool("codesign", """
            if [ "$#" = 4 ]; then
                [ "$1" = --verify ] && [ "$2" = --deep ] && [ "$3" = --strict ] && [ -d "$4" ]
                exit $?
            fi
            [ "$#" = 5 ] && [ "$1" = --verify ] && [ "$2" = --strict ] && [ "$3" = -R ] || exit 1
            hash=$(cat "$5/hash") || exit 1
            requirement="=identifier \"dev.libercode.app\" and cdhash H\"$hash\"$FIXTURE_TEAM_REQUIREMENT"
            [ "$4" = "$requirement" ]
            """);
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
        var team = signed ? TestTeam : null;
        processStart.Environment["FIXTURE_TEAM_REQUIREMENT"] = signed
            ? $" and anchor apple generic and certificate leaf[subject.OU] = \"{TestTeam}\""
            : "";
        processStart.Environment["FAIL_NEW"] = failLaunchingNew ? "1" : "0";
        var oldRequirement = MacAppUpdateInstaller.CreateBundleRequirement(new(OldHash, team));
        var newRequirement = MacAppUpdateInstaller.CreateBundleRequirement(new(NewHash, team));
        foreach (var arg in new[] { script, transaction, target, "2147483647", oldRequirement, newRequirement, "1.0.0", "1.2.3",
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
