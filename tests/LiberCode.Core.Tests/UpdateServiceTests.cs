using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.2.3+abc123", 1, 2, 3)]
    [InlineData("0.2.0-beta.1", 0, 2, 0)]
    [InlineData("2.0.1", 2, 0, 1)]
    public void AppVersionProvider_ParsesInformationalVersionsSafely(string raw, int major, int minor, int build)
    {
        Assert.True(AppVersionProvider.TryParseVersion(raw, out var ver));
        Assert.Equal(new Version(major, minor, build), ver);
    }

    [Fact]
    public void UpdateService_DeserializesSourceGenAndMatchesPlatformAsset()
    {
        const string json = """
            [
              {
                "tag_name": "v0.3.0-rc1",
                "name": "0.3.0-rc1",
                "body": "prerelease",
                "html_url": "https://github.com/libercode/LiberCode/releases/tag/v0.3.0-rc1",
                "draft": false,
                "prerelease": true,
                "assets": []
              },
              {
                "tag_name": "v0.2.0",
                "name": "0.2.0",
                "body": "### Highlights\n- NativeAOT update pill",
                "html_url": "https://github.com/libercode/LiberCode/releases/tag/v0.2.0",
                "draft": false,
                "prerelease": false,
                "assets": [
                  { "name": "LiberCode_0.2.0.osx-arm64.zip", "browser_download_url": "https://example.com/mac-arm64.zip", "size": 1024 },
                  { "name": "LiberCode_0.2.0.win-x64.zip", "browser_download_url": "https://example.com/win-x64.zip", "size": 2048 },
                  { "name": "LiberCode-0.2.0.linux.x86_64.AppImage", "browser_download_url": "https://example.com/linux.AppImage", "size": 3072 }
                ]
              }
            ]
            """;

        var releases = JsonSerializer.Deserialize(json, UpdateJsonContext.Default.ListGitHubReleaseDto);
        var macUpdate = UpdateService.SelectBestUpdate(releases, new Version(0, 1, 0), "Darwin", Architecture.Arm64);
        Assert.NotNull(macUpdate);
        Assert.Equal(new Version(0, 2, 0), macUpdate!.Version);
        Assert.Equal("LiberCode_0.2.0.osx-arm64.zip", macUpdate.MatchedAsset?.Name);

        var winUpdate = UpdateService.SelectBestUpdate(releases, new Version(0, 1, 0), "Windows", Architecture.X64);
        Assert.Equal("LiberCode_0.2.0.win-x64.zip", winUpdate?.MatchedAsset?.Name);

        var linuxUpdate = UpdateService.SelectBestUpdate(releases, new Version(0, 1, 0), "Linux", Architecture.X64);
        Assert.Equal("LiberCode-0.2.0.linux.x86_64.AppImage", linuxUpdate?.MatchedAsset?.Name);
    }
}
