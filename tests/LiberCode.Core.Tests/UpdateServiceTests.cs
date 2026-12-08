using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("18.0", "v18.0.0", null)]
    [InlineData("18.0.0", "v18.0", null)]
    [InlineData("9.0", "v20.0.0", "v20.0.0")]
    [InlineData("18.0", "v18.0.1", "v18.0.1")]
    [InlineData("18.0", "v19.0.0-RC.1", null)]
    [InlineData("18.0.0.1", "v18.0.0", null)]
    public async Task StableUpdateComparesNumericReleasePartsWithoutChangingOfferPolicy(
        string installed, string tag, string? expected)
    {
        var releases = new List<GitHubReleaseDto>
        {
            new(tag, null, null, $"https://github.com/pengpercy/LiberCode/releases/tag/{tag}", false, false, [])
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(releases, UpdateJsonContext.Default.ListGitHubReleaseDto);
        using var updater = new UpdateService(new AssetHandler(json));
        Assert.True(AppVersionProvider.TryParseVersion(installed, out var version));
        Assert.Equal(expected, (await updater.CheckForUpdateAsync(version))?.TagName);
    }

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

    public enum DownloadBoundary { EndOfStream, StreamDisposal, ResponseDisposal }

    [Theory]
    [InlineData(DownloadBoundary.EndOfStream, false)]
    [InlineData(DownloadBoundary.EndOfStream, true)]
    [InlineData(DownloadBoundary.StreamDisposal, false)]
    [InlineData(DownloadBoundary.StreamDisposal, true)]
    [InlineData(DownloadBoundary.ResponseDisposal, false)]
    [InlineData(DownloadBoundary.ResponseDisposal, true)]
    public async Task CancellationAtTheFinalDownloadBoundaryNeverPublishesTheInstaller(DownloadBoundary boundary, bool previousExists)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-update-boundary-");
        try
        {
            const string filename = "LiberCode-test.zip";
            byte[] previous = [4, 3, 2, 1];
            byte[] payload = [12, 23, 34, 45, 56];
            var target = Path.Combine(directory.FullName, filename);
            if (previousExists) await File.WriteAllBytesAsync(target, previous);
            using var cancellation = new CancellationTokenSource();
            int boundaryCalls = 0;
            int pendingFilesAtBoundary = -1;
            byte[]? targetAtBoundary = null;
            using var updater = new UpdateService(new BoundaryHandler(payload, boundary, () =>
            {
                if (++boundaryCalls != 1) return;
                pendingFilesAtBoundary = directory.EnumerateFiles("*.partial").Count();
                if (File.Exists(target)) targetAtBoundary = File.ReadAllBytes(target);
                cancellation.Cancel();
            }));
            var asset = new GitHubReleaseAssetDto(filename, "https://fixture.invalid/update", payload.Length);
            var progress = new List<double>();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.DownloadAssetAsync(asset, directory.FullName,
                new InlineProgress(progress.Add), cancellation.Token));

            Assert.True(boundaryCalls > 0);
            Assert.Equal(1, pendingFilesAtBoundary);
            if (previousExists)
            {
                Assert.Equal(previous, targetAtBoundary);
                Assert.Equal(previous, await File.ReadAllBytesAsync(target));
            }
            else
            {
                Assert.Null(targetAtBoundary);
                Assert.False(File.Exists(target));
            }
            Assert.Empty(directory.EnumerateFiles("*.partial"));
            Assert.Equal(99d, Assert.Single(progress));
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

    [Fact]
    public void PrefersMatchingMacDiskImageAndNeverFallsBackToAnotherArchitecture()
    {
        GitHubReleaseAssetDto[] assets =
        [
            new("LiberCode_1.2.3.osx-arm64.zip", "", 12),
            new("LiberCode_1.2.3.osx-x64.dmg", "", 12),
            new("LiberCode_1.2.3.osx-arm64.dmg", "", 12),
            new("LiberCode_1.2.3_amd64.deb", "", 12)
        ];
        Assert.Same(assets[2], UpdateService.MatchAssetForPlatform(assets, "Darwin", Architecture.Arm64));
        Assert.Same(assets[0], UpdateService.MatchAssetForPlatform(assets[..2], "Darwin", Architecture.Arm64));
        Assert.Same(assets[3], UpdateService.MatchAssetForPlatform(assets, "Linux", Architecture.X64));
        Assert.Null(UpdateService.MatchAssetForPlatform(assets, "Linux", Architecture.Arm64));
        Assert.Null(UpdateService.MatchAssetForPlatform(assets, "Darwin", Architecture.X86));
        Assert.Null(UpdateService.MatchAssetForPlatform(assets, "FreeBSD", Architecture.X64));
    }

    [Theory]
    [InlineData("https://github.com/pengpercy/LiberCode/releases/download/v1.2.3/LiberCode_1.2.3.osx-x64.dmg", true)]
    [InlineData("https://github.com/another/LiberCode/releases/download/v1.2.3/LiberCode_1.2.3.osx-x64.dmg", false)]
    [InlineData("https://github.com.evil.invalid/pengpercy/LiberCode/releases/download/v1.2.3/LiberCode_1.2.3.osx-x64.dmg", false)]
    [InlineData("http://github.com/pengpercy/LiberCode/releases/download/v1.2.3/LiberCode_1.2.3.osx-x64.dmg", false)]
    [InlineData("https://github.com/pengpercy/LiberCode/releases/download/v1.2.2/LiberCode_1.2.3.osx-x64.dmg", false)]
    [InlineData("https://github.com/pengpercy/LiberCode/releases/download/v1.2.3/LiberCode_1.2.3.osx-x64.dmg?redirect=1", false)]
    public void OnlyOfficialMatchingAssetUrlsCanBeOffered(string downloadUrl, bool allowed)
    {
        var asset = new GitHubReleaseAssetDto("LiberCode_1.2.3.osx-x64.dmg", downloadUrl, 5, "sha256:" + new string('0', 64));
        var release = new AvailableUpdate(new Version(1, 2, 3), "v1.2.3", "",
            "https://github.com/pengpercy/LiberCode/releases/tag/v1.2.3", asset);
        Assert.True(UpdateService.AllowsOfficialReleasePage(release));
        Assert.False(UpdateService.AllowsOfficialReleasePage(release with { TagName = "v1.2.4" }));
        Assert.Equal(allowed, UpdateService.AllowsOfficialAsset(release));
        Assert.False(UpdateService.AllowsOfficialAsset(release with { MatchedAsset = asset with { Size = long.MaxValue } }));
        Assert.False(UpdateService.AllowsOfficialAsset(release with { MatchedAsset = asset with { Digest = null } }));
        Assert.False(UpdateService.AllowsOfficialAsset(release with { MatchedAsset = asset with { Digest = "sha256:bad" } }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChecksDigestBeforePublishingEvenWhenAssetLengthMatches(bool correct)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-update-integrity-");
        try
        {
            byte[] payload = [11, 22, 33];
            byte[] previous = [3, 2, 1];
            var expected = correct ? payload : previous;
            var digest = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(expected));
            var asset = new GitHubReleaseAssetDto("LiberCode.dmg", "https://fixture.invalid/update", payload.Length, digest);
            var destination = Path.Combine(directory.FullName, asset.Name);
            await File.WriteAllBytesAsync(destination, previous);
            using var updater = new UpdateService(new AssetHandler(payload));
            if (correct)
                Assert.Equal(destination, await updater.DownloadAssetAsync(asset, directory.FullName));
            else
                await Assert.ThrowsAsync<IOException>(() => updater.DownloadAssetAsync(asset, directory.FullName));
            Assert.Equal(correct ? payload : previous, await File.ReadAllBytesAsync(destination));
            Assert.Equal(destination, Assert.Single(directory.EnumerateFiles()).FullName);
        }
        finally { directory.Delete(recursive: true); }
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

    private sealed class BoundaryHandler(byte[] payload, DownloadBoundary boundary, Action stop) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new BoundaryContent(new BoundaryStream(payload, boundary, stop), boundary, stop);
            content.Headers.ContentLength = payload.Length;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class BoundaryContent(Stream stream, DownloadBoundary boundary, Action stop) : StreamContent(stream)
    {
        protected override void Dispose(bool disposing)
        {
            if (disposing && boundary == DownloadBoundary.ResponseDisposal) stop();
            base.Dispose(disposing);
        }
    }

    private sealed class BoundaryStream(byte[] payload, DownloadBoundary boundary, Action stop) : MemoryStream(payload, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => AtEof(base.Read(buffer, offset, count));
        public override int Read(Span<byte> buffer) => AtEof(base.Read(buffer));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && boundary == DownloadBoundary.StreamDisposal) stop();
            base.Dispose(disposing);
        }

        private int AtEof(int read)
        {
            if (read == 0 && boundary == DownloadBoundary.EndOfStream) stop();
            return read;
        }
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
