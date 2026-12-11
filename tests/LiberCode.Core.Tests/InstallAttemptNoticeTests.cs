using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class InstallAttemptNoticeTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-install-notice-");
    private static readonly DateTimeOffset Started = DateTimeOffset.FromUnixTimeSeconds(1234);
    private static readonly string Original = "sha256:" + new string('A', 64);
    private static readonly string Replaced = "sha256:" + new string('B', 64);
    private string Package => Path.Combine(_root.FullName, "fixture.dmg");
    private string Marker => Package + ".install-attempt";

    [Fact]
    public void NoticeExpiresAndIsNotCarriedToARematchedPackage()
    {
        File.WriteAllText(Package, "inert cached package");
        File.WriteAllText(Marker, $"{Started.ToUnixTimeSeconds()}\n{new string('A', 64)}\n");
        Assert.Equal(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(8),
            InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(8)));
        Assert.Null(InstallAttemptNotice.Remaining(Package, Replaced, Started.AddSeconds(8)));
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddMinutes(15)));
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(-1)));
        File.WriteAllText(Marker, "older or malformed evidence");
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(8)));
        Assert.True(File.Exists(Marker)); // A reader never cleans up or acts on a receipt.
    }

    [Fact]
    public void MissingMarkerLeavesNoPreviousInstallNotice()
    {
        File.WriteAllText(Package, "inert cached package");
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(8)));
    }

    [Fact]
    public void ANewReceiptReplacesThePreviousAttemptAndLeavesNoTemporaryFile()
    {
        File.WriteAllText(Package, "inert cached package");
        InstallAttemptNotice.Remember(Package, Original, Started);
        Assert.NotNull(InstallAttemptNotice.Remaining(Package, Original, Started));
        InstallAttemptNotice.Remember(Package, Replaced, Started.AddSeconds(5));
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(6)));
        Assert.NotNull(InstallAttemptNotice.Remaining(Package, Replaced, Started.AddSeconds(6)));
        Assert.Equal(new[] { Package, Marker },
            _root.GetFiles().Select(path => path.FullName).OrderBy(path => path, StringComparer.Ordinal));
    }

    [Fact]
    public void AnInstallNoticeDoesNotPromiseRetryAfterThePackageMoves()
    {
        File.WriteAllText(Package, "inert cached package");
        InstallAttemptNotice.Remember(Package, Original, Started);
        Assert.NotNull(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(5)));

        var moved = Path.Combine(_root.FullName, "moved.dmg");
        File.Move(Package, moved);
        Assert.True(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(6)) is null,
            "A previous install receipt cannot promise a retry after its package was moved.");
        Directory.CreateDirectory(Package);
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(6)));
        Assert.True(File.Exists(Marker));
        Assert.Equal("inert cached package", File.ReadAllText(moved));
    }

    [Fact]
    public void AReceiptIsNotCreatedWhenThePackageIsAlreadyMissing()
    {
        InstallAttemptNotice.Remember(Package, Original, Started);
        Assert.False(File.Exists(Marker), "A missing update package must not leave a new install receipt.");
        Assert.Empty(_root.GetFiles());
    }

    public void Dispose() => _root.Delete(recursive: true);
}
