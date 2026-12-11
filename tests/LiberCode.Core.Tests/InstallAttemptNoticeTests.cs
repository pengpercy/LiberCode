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
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(8)));
    }

    [Fact]
    public void ANewReceiptReplacesThePreviousAttemptAndLeavesNoTemporaryFile()
    {
        InstallAttemptNotice.Remember(Package, Original, Started);
        Assert.NotNull(InstallAttemptNotice.Remaining(Package, Original, Started));
        InstallAttemptNotice.Remember(Package, Replaced, Started.AddSeconds(5));
        Assert.Null(InstallAttemptNotice.Remaining(Package, Original, Started.AddSeconds(6)));
        Assert.NotNull(InstallAttemptNotice.Remaining(Package, Replaced, Started.AddSeconds(6)));
        Assert.Single(_root.GetFiles());
    }

    public void Dispose() => _root.Delete(recursive: true);
}
