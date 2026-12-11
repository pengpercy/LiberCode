using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UpdatePackageTests
{
    private const string Root = "https://github.com/pengpercy/LiberCode/releases";
    private const string AppImageName = "LiberCode-1.2.3.linux.x86_64.AppImage";
    private const string WindowsName = "LiberCode_1.2.3.win-arm64.zip";
    private static readonly Version PublishedVersion = new(1, 2, 3);

    [Fact]
    public async Task ConcurrentOfficialDownloadsShareOneVerifiedAppImageAndReopenWithoutFetching()
    {
        var root = Directory.CreateTempSubdirectory("libercode-release-");
        try
        {
            var payload = AppImage();
            var candidate = Release(AppImageName, payload);
            var handler = new AssetHandler(payload);
            using var first = new UpdateService(handler);
            var directory = Path.Combine(root.FullName, "1.2.3");
            var paths = await Task.WhenAll(first.GetOrDownloadOfficialAssetAsync(candidate, directory),
                first.GetOrDownloadOfficialAssetAsync(candidate, directory));
            Assert.Equal(paths[0], paths[1]);
            Assert.Equal(1, handler.Requests);
            Assert.Equal(paths[0], await UpdateService.FindVerifiedCachedAssetAsync(candidate, directory));
            Assert.Equal(payload, await File.ReadAllBytesAsync(paths[0]));
            Assert.Single(Directory.EnumerateFiles(directory));
            if (OperatingSystem.IsLinux())
                Assert.False(File.GetUnixFileMode(paths[0]).HasFlag(UnixFileMode.UserExecute));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task CompetingReleaseInTheSameCacheFailsWhileFirstTransferIsHeld()
    {
        var root = Directory.CreateTempSubdirectory("libercode-competing-release-");
        var payload = AppImage();
        var first = Release(AppImageName, payload);
        const string nextTag = "v1.2.4";
        var nextName = AppImageName.Replace("1.2.3", "1.2.4", StringComparison.Ordinal);
        var next = new AvailableUpdate(new Version(1, 2, 4), nextTag, "", Root + "/tag/" + nextTag,
            new(nextName, Root + "/download/" + nextTag + "/" + nextName, payload.Length,
                "sha256:" + Convert.ToHexString(SHA256.HashData(payload))));
        var handler = new HeldAssetHandler(payload);
        using var firstUpdater = new UpdateService(handler);
        using var secondUpdater = new UpdateService(new AssetHandler(payload));
        var firstDirectory = Path.Combine(root.FullName, "1.2.3");
        var nextDirectory = Path.Combine(root.FullName, "1.2.4");
        Task<string>? firstResult = null;
        Task<string>? other = null;
        try
        {
            firstResult = firstUpdater.GetOrDownloadOfficialAssetAsync(first, firstDirectory);
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            other = secondUpdater.GetOrDownloadOfficialAssetAsync(next, nextDirectory);
            Assert.True(other.IsCompleted, "A different official release is rejected before the first transfer is released.");
            var rejected = await Record.ExceptionAsync(async () => { await other!; });
            Assert.Equal("UpdateDownloadAlreadyInProgressException", rejected?.GetType().Name);
            Assert.False(Directory.Exists(nextDirectory));
            Assert.False(firstResult.IsCompleted);

            handler.Release.TrySetResult();
            var installed = await firstResult;
            Assert.Equal(payload, await File.ReadAllBytesAsync(installed));
            var retry = await secondUpdater.GetOrDownloadOfficialAssetAsync(next, nextDirectory);
            Assert.Equal(payload, await File.ReadAllBytesAsync(retry));
        }
        finally
        {
            handler.Release.TrySetResult();
            if (firstResult is not null) await Record.ExceptionAsync(async () => { await firstResult!; });
            if (other is not null) await Record.ExceptionAsync(async () => { await other!; });
            root.Delete(recursive: true);
        }
    }

    private sealed class HeldAssetHandler(byte[] bytes) : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }

    [Fact]
    public async Task CorrectDigestForWrongAppImageArchitectureDoesNotOverwriteOldFile()
    {
        var root = Directory.CreateTempSubdirectory("libercode-invalid-image-");
        try
        {
            var directory = Path.Combine(root.FullName, "1.2.3");
            Directory.CreateDirectory(directory);
            var target = Path.Combine(directory, AppImageName);
            var original = AppImage();
            await File.WriteAllBytesAsync(target, original);
            var wrongArchitecture = AppImage(0xb7);
            using var updater = new UpdateService(new AssetHandler(wrongArchitecture));
            await Assert.ThrowsAsync<IOException>(() => updater.GetOrDownloadOfficialAssetAsync(
                Release(AppImageName, wrongArchitecture), directory));
            Assert.Equal(original, await File.ReadAllBytesAsync(target));
            Assert.Single(Directory.EnumerateFiles(directory));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("wrong-cpu", false)]
    [InlineData("escape", false)]
    [InlineData("duplicate", false)]
    public async Task WindowsPortableArchiveIsCheckedWithoutExtractingOrExecuting(string shape, bool valid)
    {
        var root = Directory.CreateTempSubdirectory("libercode-portable-release-");
        try
        {
            var payload = PortableWindows(shape);
            var asset = Release(WindowsName, payload);
            using var updater = new UpdateService(new AssetHandler(payload));
            var directory = Path.Combine(root.FullName, "1.2.3");
            if (valid)
            {
                var path = await updater.GetOrDownloadOfficialAssetAsync(asset, directory);
                Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(directory)));
                Assert.Equal(payload, await File.ReadAllBytesAsync(path));
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(() => updater.GetOrDownloadOfficialAssetAsync(asset, directory));
                Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
                Assert.False(File.Exists(Path.Combine(root.FullName, "escape.exe")));
            }
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfficialDownloadsAllowOnlyBoundedHttpsReleaseStorageRedirects(bool trusted)
    {
        var root = Directory.CreateTempSubdirectory("libercode-release-redirect-");
        try
        {
            var payload = AppImage();
            var handler = new AssetHandler(payload, trusted
                ? "https://release-assets.githubusercontent.com/github-production-release-asset/blob?secret=fixture"
                : "https://release-assets.github.invalid/download");
            using var updater = new UpdateService(handler);
            var directory = Path.Combine(root.FullName, "1.2.3");
            var release = Release(AppImageName, payload);
            if (trusted)
            {
                Assert.NotNull(await updater.GetOrDownloadOfficialAssetAsync(release, directory));
                Assert.Equal(2, handler.Requests);
            }
            else
            {
                await Assert.ThrowsAsync<IOException>(() => updater.GetOrDownloadOfficialAssetAsync(release, directory));
                Assert.Equal(1, handler.Requests);
                Assert.Empty(Directory.EnumerateFiles(directory));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task MissingDigestStillOffersOfficialReleasePageWithoutManagedDownload()
    {
        var candidate = Release(AppImageName, AppImage());
        var manual = candidate with { MatchedAsset = candidate.MatchedAsset! with { Digest = null } };
        using var updater = new UpdateService(new AssetHandler([]));
        var root = Directory.CreateTempSubdirectory("libercode-manual-release-");
        try
        {
            Assert.True(UpdateService.AllowsOfficialReleasePage(manual));
            Assert.False(UpdateService.AllowsOfficialAsset(manual));
            await Assert.ThrowsAsync<ArgumentException>(() => updater.GetOrDownloadOfficialAssetAsync(
                manual, Path.Combine(root.FullName, "uncreated")));
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task ManagedCacheRejectsSymlinkedRootAndLeavesItsDestinationUntouched()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-link-release-");
        try
        {
            var outside = root.CreateSubdirectory("outside");
            var actual = outside.CreateSubdirectory("1.2.3");
            var payload = AppImage();
            var candidate = Release(AppImageName, payload);
            await File.WriteAllBytesAsync(Path.Combine(actual.FullName, AppImageName), payload);
            var cache = Path.Combine(root.FullName, "updates");
            Directory.CreateSymbolicLink(cache, outside.FullName);
            var version = Path.Combine(cache, "1.2.3");
            Assert.Null(await UpdateService.FindVerifiedCachedAssetAsync(candidate, version));
            var handler = new AssetHandler(payload);
            using var updater = new UpdateService(handler);
            await Assert.ThrowsAsync<IOException>(() => updater.GetOrDownloadOfficialAssetAsync(candidate, version));
            Assert.Equal(0, handler.Requests);
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(actual.FullName, AppImageName)));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CacheCleanupRemovesOnlyOldOwnedPartialsAndSupersededPackages()
    {
        var root = Directory.CreateTempSubdirectory("libercode-uncached-release-");
        try
        {
            var now = DateTimeOffset.UtcNow;
            string Item(string version, string name, int days)
            {
                var dir = root.CreateSubdirectory(version);
                var file = Path.Combine(dir.FullName, name);
                File.WriteAllText(file, "fixture");
                File.SetLastWriteTimeUtc(file, now.UtcDateTime.AddDays(-days));
                return file;
            }
            var oldPartial = Item("1.2.3", $".libercode-update-{Guid.NewGuid():N}.partial", 2);
            var recentPartial = Item("1.2.3", $".libercode-update-{Guid.NewGuid():N}.partial", 0);
            var old = Item("1.2.2", "LiberCode_1.2.2.win-x64.zip", 8);
            var current = Item("1.2.3", AppImageName, 8);
            var unknown = Item("1.2.2", "my-manual-archive.zip", 80);
            var malformed = Item("notes", $".libercode-update-{Guid.NewGuid():N}.partial", 80);
            UpdateService.PruneOwnedUpdateCache(root.FullName, PublishedVersion, now);
            Assert.False(File.Exists(oldPartial));
            Assert.False(File.Exists(old));
            Assert.All(new[] { recentPartial, current, unknown, malformed }, file => Assert.True(File.Exists(file)));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CacheCleanupPreservesAnEquivalentTwoPartInstalledPackage()
    {
        var root = Directory.CreateTempSubdirectory("libercode-equivalent-update-cache-");
        try
        {
            var now = new DateTimeOffset(2026, 1, 31, 12, 0, 0, TimeSpan.Zero);
            var current = AddPackage("1.2");
            var genuinelyOlder = AddPackage("1.1.9");
            var currentThreePart = AddPackage("1.2.0");
            var futurePatch = AddPackage("1.2.1");

            UpdateService.PruneOwnedUpdateCache(root.FullName, new Version(1, 2, 0), now);

            Assert.True(File.Exists(current), "A two-part package tag equivalent to the running build must not be pruned.");
            Assert.False(File.Exists(genuinelyOlder));
            Assert.All(new[] { current, currentThreePart, futurePatch }, package =>
                Assert.Equal("cached fixture", File.ReadAllText(package)));

            string AddPackage(string label)
            {
                var package = Path.Combine(root.CreateSubdirectory(label).FullName, $"LiberCode_{label}.win-x64.zip");
                File.WriteAllText(package, "cached fixture");
                File.SetLastWriteTimeUtc(package, now.UtcDateTime.AddDays(-8));
                return package;
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CacheCleanupRemovesOnlyStaleReceiptsForSupersededOwnedMacPackages()
    {
        var root = Directory.CreateTempSubdirectory("libercode-stale-install-cache-");
        try
        {
            var now = new DateTimeOffset(2026, 2, 11, 12, 0, 0, TimeSpan.Zero);
            const string suffix = ".install-attempt";
            string Package(string version, string architecture = "x64") =>
                $"LiberCode_{version}.osx-{architecture}.dmg";
            string Item(string version, string name, int ageDays)
            {
                var path = Path.Combine(root.CreateSubdirectory(version).FullName, name);
                File.WriteAllText(path, "inert fixture contents");
                File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddDays(-ageDays));
                return path;
            }

            var oldPackage = Item("1.2.2", Package("1.2.2"), 8);
            var oldReceipt = Item("1.2.2", Package("1.2.2") + suffix, 8);
            var orphanReceipt = Item("1.2.1", Package("1.2.1", "arm64") + suffix, 8);
            var recentReceipt = Item("1.2.2", Package("1.2.2", "arm64") + suffix, 1);
            var installedReceipt = Item("1.2.3", Package("1.2.3") + suffix, 10);
            var futureReceipt = Item("1.2.4", Package("1.2.4") + suffix, 10);
            var wrongVersion = Item("1.2.2", Package("1.2.0") + suffix, 10);
            var userFile = Item("1.2.2", "my-manual-update.dmg" + suffix, 10);
            var unsupportedReceipt = Item("1.2.2", "LiberCode_1.2.2.win-x64.zip" + suffix, 10);
            var notCache = Item("notes", Package("1.2.0") + suffix, 10);

            UpdateService.PruneOwnedUpdateCache(root.FullName, PublishedVersion, now);

            Assert.True(!File.Exists(oldReceipt) && !File.Exists(orphanReceipt),
                "Pruning superseded Mac packages also removes their stale advisory install receipts.");
            Assert.False(File.Exists(oldPackage));
            Assert.All(new[] { recentReceipt, installedReceipt, futureReceipt, wrongVersion, userFile, unsupportedReceipt, notCache },
                path => Assert.Equal("inert fixture contents", File.ReadAllText(path)));
        }
        finally { root.Delete(true); }
    }

    private static AvailableUpdate Release(string name, byte[] payload) =>
        new(PublishedVersion, "v1.2.3", "", Root + "/tag/v1.2.3",
            new(name, Root + "/download/v1.2.3/" + name, payload.Length,
                "sha256:" + Convert.ToHexString(SHA256.HashData(payload))));

    private static byte[] AppImage(ushort cpu = 0x3e)
    {
        var header = new byte[64];
        "\u007fELF"u8.CopyTo(header);
        header[4] = 2; header[5] = 1; header[6] = 1;
        header[8] = (byte)'A'; header[9] = (byte)'I'; header[10] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18), cpu);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(52), 64);
        return header;
    }

    private static byte[] PortableWindows(string mode)
    {
        var bytes = new byte[90];
        "MZ"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(60), 64);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(64));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(68), mode == "wrong-cpu" ? (ushort)0x8664 : (ushort)0xaa64);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(88), 0x20b);
        using var storage = new MemoryStream();
        using (var archive = new ZipArchive(storage, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var exe = archive.CreateEntry("LiberCode/LiberCode.exe").Open()) exe.Write(bytes);
            if (mode == "escape") archive.CreateEntry("LiberCode/../escape.exe");
            if (mode == "duplicate") archive.CreateEntry("LiberCode/libercode.EXE");
        }
        return storage.ToArray();
    }

    private sealed class AssetHandler(byte[] bytes, string? location = null) : HttpMessageHandler
    {
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _requests);
            if (location is not null && count == 1)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri(location);
                return Task.FromResult(redirect);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
    }
}
