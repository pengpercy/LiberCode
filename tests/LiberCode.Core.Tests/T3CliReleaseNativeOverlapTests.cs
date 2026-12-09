using System.Buffers.Binary;
using System.Security.Cryptography;
using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CliReleaseNativeOverlapTests
{
    [Fact]
    public void StableOnlyNativePickerIgnoresDraftPreviewNightlyAndMalformedNewerRows()
    {
        // T3 packages/shared/src/cliRelease.test.ts:28: only the native stable-channel analogue.
        GitHubReleaseDto[] releases =
        [
            Release("v1.2.4-preview.20260912.9", draft: true),
            Release("v1.2.4-preview.20260912.8"),
            Release("v1.2.4-nightly.20260912.7"),
            Release("desktop-preview"),
            Release("v1.2.3"),
            Release("v1.2.3-nightly.20260911.2"),
            Release("vv22.0.0"), Release("v021.0.0"), Release("v 20.0.0"),
            Release("v19.0.0", draft: true), Release("v18.0.0", prerelease: true),
            Release("v1.2.2")
        ];
        var stable = Assert.IsType<AvailableUpdate>(UpdateService.SelectBestUpdate(releases, new Version(1, 2, 0)));
        Assert.Equal("v1.2.3", stable.TagName);
        Assert.True(UpdateService.AllowsOfficialReleasePage(stable));
        Assert.Null(UpdateService.SelectBestUpdate(releases, new Version(1, 2, 3)));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("B")]
    public void NativeTypedDigestAcceptsHexCaseWithoutAcceptingManifestLines(string character)
    {
        // :6 only digest hex casing is equivalent; no sha256sum manifest can authorize a native asset.
        var digest = new string(character[0], 64);
        Assert.True(UpdateService.TryReadSha256("sha256:" + digest, out var typed));
        Assert.Equal(digest.ToUpperInvariant(), Convert.ToHexString(typed));
        Assert.False(UpdateService.TryReadSha256(digest + "  t3-1.2.3-linux-x64.tar.gz", out _));
        Assert.False(UpdateService.TryReadSha256(digest + " *t3-1.2.3-win32-x64.zip", out _));
        Assert.False(UpdateService.TryReadSha256("not a checksum line", out _));
    }

    [Fact]
    public async Task NativeSyntheticCacheChecksContainerWithoutExtractingOrExecuting()
    {
        // :20's platform tar/bsdtar resolver has no native equivalent. This is offline native parsing only.
        var directory = Directory.CreateTempSubdirectory("libercode-native-cli-release-overlap-");
        try
        {
            const string name = "LiberCode-1.2.3.linux.x86_64.AppImage";
            var path = Path.Combine(directory.FullName, name);
            var prefix = new byte[64];
            "\u007fELF"u8.CopyTo(prefix);
            prefix[4] = 2; prefix[5] = 1; prefix[6] = 1;
            prefix[8] = (byte)'A'; prefix[9] = (byte)'I'; prefix[10] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(18), 0x3e);
            BinaryPrimitives.WriteUInt16LittleEndian(prefix.AsSpan(52), 64);
            var verified = WithDigest(prefix);
            await File.WriteAllBytesAsync(path, prefix);
            Assert.Equal(path, await UpdateService.FindVerifiedCachedAssetAsync(verified, directory.FullName));
            Assert.Single(directory.EnumerateFileSystemInfos());

            prefix[0] = 0;
            await File.WriteAllBytesAsync(path, prefix);
            Assert.Null(await UpdateService.FindVerifiedCachedAssetAsync(verified, directory.FullName));
            // Having a matching digest is still not enough for an invalid container.
            Assert.Null(await UpdateService.FindVerifiedCachedAssetAsync(WithDigest(prefix), directory.FullName));
            Assert.Single(directory.EnumerateFileSystemInfos());

            static AvailableUpdate WithDigest(byte[] shapedBytes) => new(new Version(1, 2, 3), "v1.2.3", "",
                "https://github.com/pengpercy/LiberCode/releases/tag/v1.2.3",
                new(name, $"https://github.com/pengpercy/LiberCode/releases/download/v1.2.3/{name}", shapedBytes.Length,
                    "SHA256:" + Convert.ToHexString(SHA256.HashData(shapedBytes))));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static GitHubReleaseDto Release(string tag, bool draft = false, bool prerelease = false) =>
        new(tag, null, null, $"https://github.com/pengpercy/LiberCode/releases/tag/{tag}", draft, prerelease, []);
}
