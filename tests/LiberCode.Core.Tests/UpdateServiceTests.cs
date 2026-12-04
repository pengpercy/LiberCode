using System.Net;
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledAssetDownloadDoesNotPublishPartialOrReplacePreviousCopy(bool previousExists)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-update-test-");
        try
        {
            const string filename = "LiberCode-test.zip";
            var target = Path.Combine(directory.FullName, filename);
            if (previousExists) await File.WriteAllTextAsync(target, "previous complete update");
            using var cancellation = new CancellationTokenSource();
            var payload = new byte[64 * 1024];
            using var updater = new UpdateService(new AssetHandler(payload));
            var asset = new GitHubReleaseAssetDto(filename, "https://fixture.invalid/update", payload.Length);

            var observedDuringCopy = false;
            var progress = new InlineProgress(percent =>
            {
                Assert.InRange(percent, 1, 99);
                Assert.Equal(previousExists, File.Exists(target));
                Assert.Single(directory.EnumerateFiles("*.partial"));
                observedDuringCopy = true;
                cancellation.Cancel();
            });

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.DownloadAssetAsync(
                asset, directory.FullName, progress, cancellation.Token));

            Assert.True(observedDuringCopy);
            Assert.Empty(directory.EnumerateFiles("*.partial"));
            Assert.Equal(previousExists, File.Exists(target));
            if (previousExists)
                Assert.Equal("previous complete update", await File.ReadAllTextAsync(target));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task CompletedAssetReplacesPreviousCopyBeforeReportingFinished()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-update-test-");
        try
        {
            const string filename = "LiberCode-test.zip";
            byte[] payload = [1, 2, 3, 4];
            var target = Path.Combine(directory.FullName, filename);
            await File.WriteAllTextAsync(target, "previous complete update");
            using var updater = new UpdateService(new AssetHandler(payload));
            var asset = new GitHubReleaseAssetDto(filename, "https://fixture.invalid/update", payload.Length);
            var completed = false;

            var result = await updater.DownloadAssetAsync(asset, directory.FullName, new InlineProgress(percent =>
            {
                if (percent < 100) return;
                Assert.Equal(payload, File.ReadAllBytes(target));
                completed = true;
            }));

            Assert.Equal(target, result);
            Assert.True(completed);
            Assert.Equal(target, Assert.Single(directory.EnumerateFiles()).FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("../other.zip")]
    [InlineData("C:\\other.zip")]
    [InlineData("/other.zip")]
    [InlineData("..")]
    public async Task UnsafeAssetNameIsRejectedBeforeCreatingDirectory(string filename)
    {
        var root = Directory.CreateTempSubdirectory("libercode-update-test-");
        try
        {
            var directory = Path.Combine(root.FullName, "not-created");
            using var updater = new UpdateService(new AssetHandler([1]));
            var asset = new GitHubReleaseAssetDto(filename, "https://fixture.invalid/update", 1);
            await Assert.ThrowsAsync<ArgumentException>(() => updater.DownloadAssetAsync(asset, directory));
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task UnexpectedLengthLeavesPreviousAssetIntact(int expectedLength)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-update-test-");
        try
        {
            const string filename = "LiberCode-test.zip";
            var target = Path.Combine(directory.FullName, filename);
            await File.WriteAllTextAsync(target, "previous complete update");
            using var updater = new UpdateService(new AssetHandler([1, 2], expectedLength));
            var asset = new GitHubReleaseAssetDto(filename, "https://fixture.invalid/update", expectedLength);
            var completed = false;
            await Assert.ThrowsAsync<IOException>(() => updater.DownloadAssetAsync(asset, directory.FullName,
                new InlineProgress(percent => completed |= percent >= 100)));
            Assert.False(completed);
            Assert.Equal("previous complete update", await File.ReadAllTextAsync(target));
            Assert.Equal(target, Assert.Single(directory.EnumerateFiles()).FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task CheckForUpdateUsesPublishedRepositoryAndReportsHttpFailures()
    {
        using var updater = new UpdateService(new ReleaseErrorHandler());
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => updater.CheckForUpdateAsync(new Version(0, 1, 7)));
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
    }

    private sealed class ReleaseErrorHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.github.com/repos/pengpercy/LiberCode/releases?per_page=10", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class AssetHandler(byte[] payload, long? headerLength = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new ByteArrayContent(payload);
            if (headerLength is not null) content.Headers.ContentLength = headerLength;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
