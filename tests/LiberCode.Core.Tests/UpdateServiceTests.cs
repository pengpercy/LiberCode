using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;
using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("18.0", "v18.0.0", null)]
    [InlineData("18.0.0", "v18.0", null)]
    [InlineData("18.0.0", "v18.0.0.0", null)]
    [InlineData("18.1", "v18.1.0.0", null)]
    [InlineData("18.0.0.0", "v18.0.0", null)]
    [InlineData("18.0.0", "v18.0.0.1", "v18.0.0.1")]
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
        var found = (await updater.CheckForUpdateAsync(version))?.TagName;
        Assert.True(expected == found,
            $"Only a numerically newer release is offered; installed {installed}, tag {tag}, actual {found ?? "(none)"}.");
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
    public async Task StableReleaseRemainsVisibleWhenTheListPageIsAllNightly()
    {
        var handler = new StableReleasePageHandler(10, "v1.2.4", prereleaseFallback: false);
        using var updater = new UpdateService(handler);
        var offered = await updater.CheckForUpdateAsync(new Version(1, 2, 3));
        Assert.True(offered?.TagName == "v1.2.4",
            "A full page of nightly entries does not hide the newer official stable release.");
        Assert.Equal(new[] { "releases?per_page=10", "releases/latest" }, handler.Requests);
        Assert.Equal("Stable fixture", offered!.ReleaseNotes);
    }

    [Theory]
    [InlineData(9, "v1.2.4", false, 1)]
    [InlineData(10, "v1.2.4-nightly.1", true, 2)]
    [InlineData(10, "v1.2.3", false, 2)]
    [InlineData(10, null, false, 2)]
    public async Task StableFallbackDoesNotOfferNightlyOrDowngrade(int entries, string? fallback, bool prerelease, int requests)
    {
        var handler = new StableReleasePageHandler(entries, fallback, prerelease);
        using var updater = new UpdateService(handler);
        Assert.Null(await updater.CheckForUpdateAsync(new Version(1, 2, 3)));
        Assert.Equal(requests, handler.Requests.Count);
    }

    private sealed class StableReleasePageHandler(int count, string? fallback, bool prereleaseFallback) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string prefix = "/repos/pengpercy/LiberCode/";
            var uri = request.RequestUri!;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("api.github.com", uri.Host);
            Assert.StartsWith(prefix, uri.PathAndQuery, StringComparison.Ordinal);
            var path = uri.PathAndQuery[prefix.Length..];
            Requests.Add(path);
            return Task.FromResult(path switch
            {
                "releases?per_page=10" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Serialize(Enumerable.Range(1, count).Select(i =>
                        Fixture($"v2.0.0-nightly.{i}", prerelease: true)).ToList()))
                },
                "releases/latest" when fallback is not null => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Serialize([Fixture(fallback, prereleaseFallback)])[1..^1])
                },
                "releases/latest" => new HttpResponseMessage(HttpStatusCode.NotFound),
                _ => throw new InvalidOperationException("Unexpected fixture endpoint.")
            });
        }

        private static GitHubReleaseDto Fixture(string tag, bool prerelease) => new(tag, null,
            "Stable fixture", $"https://github.com/pengpercy/LiberCode/releases/tag/{tag}", false, prerelease, []);
        private static byte[] Serialize(List<GitHubReleaseDto> releases) =>
            JsonSerializer.SerializeToUtf8Bytes(releases, UpdateJsonContext.Default.ListGitHubReleaseDto);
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


    [Theory]
    [InlineData(HttpStatusCode.PartialContent)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task UpdateDownloadRejectsSuccessWithoutACompleteFile(HttpStatusCode status)
    {
        var directory = Directory.CreateTempSubdirectory("libercode-update-incomplete-response-");
        try
        {
            var asset = new GitHubReleaseAssetDto("fixture.zip", "https://fixture.invalid/update", 0, null);
            var target = Path.Combine(directory.FullName, asset.Name);
            byte[] prior = [1, 2, 3, 4, 5, 6];
            await File.WriteAllBytesAsync(target, prior);
            using var updater = new UpdateService(new ControlledDownloadHandler(_ =>
            {
                var payload = status == HttpStatusCode.PartialContent ? new byte[] { 3, 4 } : [];
                var content = new ByteArrayContent(payload);
                if (status == HttpStatusCode.PartialContent)
                    content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(2, 3, 6);
                return Task.FromResult(new HttpResponseMessage(status) { Content = content });
            }), downloadTime: new DownloadClock());

            var error = await Record.ExceptionAsync(() => updater.DownloadAssetAsync(asset, directory.FullName));
            Assert.True(error is IOException { Message: "The update response did not contain a complete file." },
                "A new file download must reject HTTP 206 or 204 before replacing the cached file.");
            Assert.Equal(prior, await File.ReadAllBytesAsync(target));
            Assert.Equal(target, Assert.Single(directory.EnumerateFiles()).FullName);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("bad-range")]
    [InlineData("bad-prefix")]
    public Task OfficialUpdateResumesOnlyTheNewlyWrittenPrefix(string shape) => CheckUpdateResumedRange(shape);

    [Theory]
    [InlineData("early-eof")]
    [InlineData("response-ended")]
    public Task OfficialUpdateResumesAfterItsResponseEndsEarly(string shape) => CheckUpdateResumedRange(shape);

    [Fact]
    public Task OfficialUpdateRetriesATransportTimeoutWithoutLosingItsRange() => CheckUpdateResumedRange("transport-timeout");

    private static async Task CheckUpdateResumedRange(string shape)
    {
        var clock = new DownloadClock();
        using var stalled = new DownloadChunks();
        var root = Directory.CreateTempSubdirectory("libercode-update-resume-");
        try
        {
            const string name = "LiberCode-1.2.3.linux.x86_64.AppImage";
            const string github = "https://github.com/pengpercy/LiberCode/releases";
            const int prefixLength = 21;
            var payload = new byte[64];
            "\u007fELF"u8.CopyTo(payload);
            payload[4] = 2; payload[5] = 1; payload[6] = 1;
            payload[8] = (byte)'A'; payload[9] = (byte)'I'; payload[10] = 2;
            payload[18] = 0x3e; payload[52] = 64;
            var digest = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload));
            var candidate = new AvailableUpdate(new Version(1, 2, 3), "v1.2.3", "", github + "/tag/v1.2.3",
                new(name, github + "/download/v1.2.3/" + name, payload.Length, digest));
            var directory = root.CreateSubdirectory("1.2.3").FullName;
            var target = Path.Combine(directory, name);
            byte[] prior = [9, 8, 7];
            await File.WriteAllBytesAsync(target, prior);

            var ranges = new List<string?>();
            using var updater = new UpdateService(new RangeRecordingHandler(request =>
            {
                ranges.Add(request.Headers.Range?.ToString());
                if (ranges.Count == 1)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stalled) };
                if (ranges.Count == 2 && shape == "transport-timeout")
                    throw new HttpRequestException("inert no-headers failure", new TimeoutException("inert transport deadline"));
                var suffix = new ByteArrayContent(payload[prefixLength..]);
                suffix.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(
                    shape == "bad-range" ? prefixLength - 1 : prefixLength, payload.Length - 1, payload.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = suffix };
            }), downloadTime: clock);
            var running = updater.GetOrDownloadOfficialAssetAsync(candidate, directory);
            await stalled.WaitForReadAsync();
            for (var i = 0; i < prefixLength; i++)
            {
                stalled.Deliver(i == 0 && shape == "bad-prefix" ? (byte)4 : payload[i]);
                await stalled.WaitForReadAsync();
            }
            Assert.Equal(prior, await File.ReadAllBytesAsync(target));
            Assert.Equal(TimeSpan.FromSeconds(60), await clock.WaitForCreatedTimerAsync());
            if (shape is "early-eof" or "response-ended")
            {
                stalled.Finish(shape == "response-ended"
                    ? new HttpIOException(HttpRequestError.ResponseEnded, "inert response ended before its expected bytes")
                    : null);
                var delay = clock.WaitForCreatedTimerAsync();
                var next = await Task.WhenAny(running, delay);
                if (next == running) _ = running.Exception;
                Assert.True(ReferenceEquals(next, delay) && !running.IsCompleted,
                    "An official response ending early retries the owned prefix instead of discarding it.");
                Assert.Equal(TimeSpan.FromSeconds(2), await delay);
                Assert.Equal(prior, await File.ReadAllBytesAsync(target));
            }
            else
            {
                clock.Advance(TimeSpan.FromSeconds(60));
                Assert.Equal(TimeSpan.FromSeconds(2), await clock.WaitForCreatedTimerAsync());
            }
            clock.Advance(TimeSpan.FromSeconds(2));
            if (shape == "transport-timeout")
            {
                Assert.Equal(TimeSpan.FromSeconds(60), await clock.WaitForCreatedTimerAsync());
                var nextDelay = clock.WaitForCreatedTimerAsync();
                var next = await Task.WhenAny(running, nextDelay);
                if (next == running) _ = running.Exception;
                Assert.True(ReferenceEquals(next, nextDelay) && !running.IsCompleted,
                    "A resumed request that times out before headers retains its owned offset for the next retry.");
                Assert.Equal(TimeSpan.FromSeconds(4), await nextDelay);
                clock.Advance(TimeSpan.FromSeconds(4));
            }
            string? result = null;
            var error = await Record.ExceptionAsync(async () => { result = await running.WaitAsync(IdleTestDeadline); });
            var suffixRequest = $"bytes={prefixLength}-";
            var expectedRanges = shape == "transport-timeout"
                ? new string?[] { null, suffixRequest, suffixRequest }
                : new string?[] { null, suffixRequest };
            Assert.True(ranges.SequenceEqual(expectedRanges),
                "Verified retries request only the suffix after the owned prefix.");
            if (shape is "valid" or "transport-timeout" or "early-eof" or "response-ended")
            {
                Assert.Null(error);
                Assert.Equal(target, result);
                Assert.Equal(payload, await File.ReadAllBytesAsync(target));
            }
            else
            {
                var rejected = Assert.IsType<IOException>(error);
                Assert.Contains(shape == "bad-range" ? "range" : "digest", rejected.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(prior, await File.ReadAllBytesAsync(target));
            }
            Assert.Equal(target, Assert.Single(Directory.EnumerateFiles(directory)));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfficialUpdateRetriesWithBackoffWithoutAdoptingAnExistingFile(bool cancelInBackoff)
    {
        var clock = new DownloadClock();
        var pending = Channel.CreateUnbounded<(string? Range, CancellationToken Token)>();
        using var cancel = new CancellationTokenSource();
        var root = Directory.CreateTempSubdirectory("libercode-update-retry-cap-");
        try
        {
            const string name = "LiberCode-1.2.3.linux.x86_64.AppImage";
            const string github = "https://github.com/pengpercy/LiberCode/releases";
            var candidate = new AvailableUpdate(new Version(1, 2, 3), "v1.2.3", "", github + "/tag/v1.2.3",
                new(name, github + "/download/v1.2.3/" + name, 64, "sha256:" + new string('0', 64)));
            var directory = root.CreateSubdirectory("1.2.3").FullName;
            var target = Path.Combine(directory, name);
            var unrelated = Path.Combine(directory, "unrelated.partial");
            byte[] previous = [9, 8, 7];
            byte[] independent = [5, 4, 3, 2];
            await File.WriteAllBytesAsync(target, previous);
            await File.WriteAllBytesAsync(unrelated, independent);

            using var updater = new UpdateService(new StalledRequestHandler(async (request, token) =>
            {
                pending.Writer.TryWrite((request.Headers.Range?.ToString(), token));
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("The fake transport should be cancelled before receiving headers.");
            }), downloadTime: clock);
            var result = updater.GetOrDownloadOfficialAssetAsync(candidate, directory, ct: cancel.Token);
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var request = await pending.Reader.ReadAsync().AsTask().WaitAsync(IdleTestDeadline);
                Assert.Null(request.Range);
                Assert.Equal(TimeSpan.FromSeconds(60), await clock.WaitForCreatedTimerAsync());
                clock.Advance(TimeSpan.FromSeconds(60));
                Assert.True(request.Token.IsCancellationRequested);
                if (attempt == 3) break;

                var delay = clock.WaitForCreatedTimerAsync();
                var next = await Task.WhenAny(result, delay);
                if (next == result) _ = result.Exception;
                Assert.True(ReferenceEquals(next, delay) && !result.IsCompleted,
                    "An official update with no owned prefix schedules a bounded retry.");
                var expected = TimeSpan.FromSeconds(2 << attempt);
                Assert.Equal(expected, await delay);
                Assert.False(pending.Reader.TryPeek(out _));
                if (cancelInBackoff)
                {
                    cancel.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(IdleTestDeadline));
                    break;
                }
                clock.Advance(expected - TimeSpan.FromMilliseconds(1));
                Assert.False(pending.Reader.TryPeek(out _));
                clock.Advance(TimeSpan.FromMilliseconds(1));
            }
            if (!cancelInBackoff)
                await Assert.ThrowsAsync<TimeoutException>(() => result.WaitAsync(IdleTestDeadline));
            Assert.False(pending.Reader.TryPeek(out _));
            Assert.Equal(previous, await File.ReadAllBytesAsync(target));
            Assert.Equal(independent, await File.ReadAllBytesAsync(unrelated));
            Assert.Equal(new[] { target, unrelated }.Order(), Directory.EnumerateFiles(directory).Order());
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class StalledRequestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> response)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => response(request, ct);
    }

    private sealed class RangeRecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(response(request));
    }

    [Fact]
    public async Task UpdateDownloadTimesOutAfterSixtySecondsWithoutHeaders()
    {
        var clock = new DownloadClock();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var updater = new UpdateService(new ControlledDownloadHandler(async token =>
        {
            entered.TrySetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("A stalled request must be cancelled.");
        }), downloadTime: clock);
        var directory = Directory.CreateTempSubdirectory("libercode-update-idle-");
        try
        {
            var download = updater.DownloadAssetAsync(TestDownload, directory.FullName);
            var requestToken = await entered.Task.WaitAsync(IdleTestDeadline);
            clock.Advance(TimeSpan.FromMilliseconds(59_999));
            Assert.False(requestToken.IsCancellationRequested);
            Assert.False(download.IsCompleted);
            clock.Advance(TimeSpan.FromMilliseconds(1));

            var error = await Assert.ThrowsAsync<TimeoutException>(() => download.WaitAsync(IdleTestDeadline));
            Assert.Equal("Update download made no progress for 60 seconds.", error.Message);
            Assert.True(requestToken.IsCancellationRequested);
            Assert.Empty(directory.EnumerateFiles());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task UpdateDownloadWithRegularChunksLivesBeyondTheIdleLimit()
    {
        var clock = new DownloadClock();
        using var stream = new DownloadChunks();
        using var updater = new UpdateService(ForChunks(stream), downloadTime: clock);
        var directory = Directory.CreateTempSubdirectory("libercode-update-idle-");
        try
        {
            var download = updater.DownloadAssetAsync(TestDownload, directory.FullName);
            await stream.WaitForReadAsync();
            for (byte next = 1; next <= 6; next++)
            {
                clock.Advance(TimeSpan.FromSeconds(30));
                Assert.False(download.IsCompleted);
                stream.Deliver(next);
                await stream.WaitForReadAsync();
            }
            stream.Finish();
            var target = await download.WaitAsync(IdleTestDeadline);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, await File.ReadAllBytesAsync(target));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task UpdateDownloadWithAStalledBodyPreservesTheExistingFile()
    {
        var clock = new DownloadClock();
        using var stream = new DownloadChunks();
        using var updater = new UpdateService(ForChunks(stream), downloadTime: clock);
        var directory = Directory.CreateTempSubdirectory("libercode-update-idle-");
        try
        {
            var target = Path.Combine(directory.FullName, TestDownload.Name);
            await File.WriteAllTextAsync(target, "previous complete update");
            var download = updater.DownloadAssetAsync(TestDownload, directory.FullName);
            await stream.WaitForReadAsync();
            clock.Advance(TimeSpan.FromSeconds(45));
            stream.Deliver(1);
            await stream.WaitForReadAsync();
            clock.Advance(TimeSpan.FromSeconds(59));
            Assert.False(download.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));

            var error = await Assert.ThrowsAsync<TimeoutException>(() => download.WaitAsync(IdleTestDeadline));
            Assert.Equal("Update download made no progress for 60 seconds.", error.Message);
            Assert.Equal("previous complete update", await File.ReadAllTextAsync(target));
            Assert.Empty(directory.EnumerateFiles("*.partial"));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static readonly TimeSpan IdleTestDeadline = TimeSpan.FromSeconds(5);
    private static readonly GitHubReleaseAssetDto TestDownload = new("asset.zip", "https://update.example.test/asset.zip", 6);

    private static ControlledDownloadHandler ForChunks(Stream stream) => new(_ =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) }));

    private sealed class ControlledDownloadHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(ct);
    }

    private sealed class DownloadChunks : Stream
    {
        private readonly Channel<bool> _reads = Channel.CreateUnbounded<bool>();
        private readonly Channel<byte?> _data = Channel.CreateUnbounded<byte?>();
        public Task<bool> WaitForReadAsync() => _reads.Reader.ReadAsync().AsTask().WaitAsync(IdleTestDeadline);
        public void Deliver(byte value) => _data.Writer.TryWrite(value);
        private Exception? _endError;

        public void Finish(Exception? error = null)
        {
            _endError = error;
            _data.Writer.TryWrite(null);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _reads.Writer.TryWrite(true);
            var next = await _data.Reader.ReadAsync(cancellationToken);
            if (next is not byte value)
            {
                if (_endError is { } error) throw error;
                return 0;
            }
            buffer.Span[0] = value;
            return 1;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class DownloadClock : TimeProvider
    {
        private readonly object _gate = new();
        private TimeSpan _now;
        private Timer? _timer;
        private readonly Channel<TimeSpan> _createdTimers = Channel.CreateUnbounded<TimeSpan>();
        public Task<TimeSpan> WaitForCreatedTimerAsync() => _createdTimers.Reader.ReadAsync().AsTask().WaitAsync(IdleTestDeadline);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_gate)
            {
                if (_timer is { Due: not null }) throw new InvalidOperationException("Only one active update timer is expected.");
                _timer = new Timer(this, callback, state);
                _timer.Change(dueTime, period);
                _createdTimers.Writer.TryWrite(dueTime);
                return _timer;
            }
        }

        public void Advance(TimeSpan amount)
        {
            Timer? elapsed = null;
            lock (_gate)
            {
                _now += amount;
                if (_timer?.Due is TimeSpan due && due <= _now)
                {
                    elapsed = _timer;
                    elapsed.Due = null;
                }
            }
            elapsed?.Fire();
        }

        private sealed class Timer(DownloadClock clock, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public TimeSpan? Due { get; set; }
            public void Fire() => callback(state);
            public bool Change(TimeSpan due, TimeSpan period)
            {
                if (period != Timeout.InfiniteTimeSpan) throw new NotSupportedException();
                lock (clock._gate)
                {
                    if (_disposed) return false;
                    Due = due == Timeout.InfiniteTimeSpan ? null : clock._now + due;
                    return true;
                }
            }
            public void Dispose()
            {
                lock (clock._gate)
                {
                    _disposed = true;
                    Due = null;
                    if (ReferenceEquals(clock._timer, this)) clock._timer = null;
                }
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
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
