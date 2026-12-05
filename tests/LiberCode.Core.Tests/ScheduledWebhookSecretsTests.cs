using LiberCode.Core.Automation;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ScheduledWebhookSecretsTests : IDisposable
{
    private const string First = "0123456789abcdef0123456789abcdef";
    private const string Second = "fedcba9876543210fedcba9876543210";
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-webhook-vault-");
    private string Database => Path.Combine(FixtureRoot, "data.db");
    private string Vault => Database + ScheduledWebhookSecrets.DirectorySuffix;
    // On macOS, GetTempPath often uses the system's /var -> /private/var alias.
    private string FixtureRoot => OperatingSystem.IsMacOS() && _fixture.FullName.StartsWith("/var/", StringComparison.Ordinal)
        ? "/private" + _fixture.FullName : _fixture.FullName;

    [Fact]
    public void RoundTripsTwoDifferentEndpointSecretsWithoutOverwriting()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var store = new ScheduledWebhookSecrets(Database);
        Assert.Null(store.Read(First));
        Assert.False(Directory.Exists(Vault));

        var original = store.Create(First);
        var rotated = store.Create(Second);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", original);
        Assert.NotEqual(original, rotated);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Vault));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(Vault, First)));
        Assert.Equal(original, new ScheduledWebhookSecrets(Database).Read(First));
        Assert.Throws<IOException>(() => store.Create(First));
        Assert.Equal(original, store.Read(First));

        store.Delete(First);
        store.Delete(First);
        Assert.Null(store.Read(First));
        Assert.Equal(rotated, store.Read(Second));
        Assert.False(File.Exists(Database));
        Assert.DoesNotContain(Directory.GetFiles(Vault), file => file.EndsWith(".tmp", StringComparison.Ordinal));
    }

    [Fact]
    public void WeakModeAndSymlinkLeafNeverProvideSecrets()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var store = new ScheduledWebhookSecrets(Database);
        var secret = store.Create(First);
        var originalPath = Path.Combine(Vault, First);
        File.SetUnixFileMode(originalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        Assert.Null(store.Read(First));
        File.SetUnixFileMode(originalPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.CreateSymbolicLink(Path.Combine(Vault, Second), originalPath);
        Assert.Null(store.Read(Second));
        Assert.Throws<IOException>(() => store.Create(Second));
        Assert.Throws<IOException>(() => store.Delete(Second));
        Assert.Equal(secret, store.Read(First));

        File.SetUnixFileMode(Vault, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherExecute);
        Assert.Null(store.Read(First));
        Assert.Throws<IOException>(() => store.Create(Second));
    }

    [Fact]
    public void RefusesSymlinkVaultOrAncestorAndEndpointPathTraversal()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var outside = Path.Combine(FixtureRoot, "outside");
        Directory.CreateDirectory(outside, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateSymbolicLink(Vault, outside);

        var store = new ScheduledWebhookSecrets(Database);
        Assert.Throws<IOException>(() => store.Create(First));
        Assert.Null(store.Read(First));
        Assert.Throws<ArgumentException>(() => store.Create("../outside"));
        Assert.Null(store.Read(First.ToUpperInvariant()));

        var alias = Path.Combine(FixtureRoot, "alias");
        Directory.CreateSymbolicLink(alias, outside);
        var aliased = new ScheduledWebhookSecrets(Path.Combine(alias, "another.db"));
        Assert.Null(aliased.Read(First));
        Assert.Throws<IOException>(() => aliased.Create(First));
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
