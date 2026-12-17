using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LinuxManagedProjectFolderTests
{
    [Fact]
    public void CreatesOnlyAnExactNewPrivateLeafAndRetainsItsIdentity()
    {
        if (!OperatingSystem.IsLinux() || !LinuxManagedProjectFolder.IsSupported) return;
        var home = Directory.CreateTempSubdirectory("libercode-managed-home-");
        try
        {
            var app = Directory.CreateDirectory(Path.Combine(home.FullName, ".libercode"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var database = Path.Combine(app.FullName, "libercode.db");
            File.WriteAllText(database, "");
            File.SetUnixFileMode(database, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, "../escape", home.FullName));
            using var created = LinuxManagedProjectFolder.TryCreateForHome(database, "pinball-stats", home.FullName);
            Assert.NotNull(created);
            var root = Path.Combine(app.FullName, LinuxManagedProjectFolder.RootDirectoryName);
            Assert.Equal(Path.Combine(root, "pinball-stats"), created.Path);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(created.Path));
            Assert.True(created.StillCurrent());
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, "pinball-stats", home.FullName));
            File.WriteAllText(Path.Combine(root, "occupied"), "fixture");
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, "occupied", home.FullName));
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(root, "occupied")));
            const UnixFileMode privateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var longest = new string('a', 64);
            using var second = LinuxManagedProjectFolder.TryCreateForHome(database, longest, home.FullName);
            Assert.NotNull(second);
            Assert.Equal(longest, Path.GetFileName(second.Path));
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, longest + "a", home.FullName));
            File.SetUnixFileMode(database, privateFile | UnixFileMode.GroupWrite);
            Assert.False(second.StillCurrent());
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, "blocked-by-db", home.FullName));
            Assert.False(Directory.Exists(Path.Combine(root, "blocked-by-db")));
            File.SetUnixFileMode(database, privateFile);
            Assert.True(second.StillCurrent());
            Directory.Move(created.Path, Path.Combine(root, "preserved"));
            Directory.CreateDirectory(created.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Assert.False(created.StillCurrent());
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public void RefusesExistingLinkedPrivateRootOrLinkedLeaf()
    {
        if (!OperatingSystem.IsLinux() || !LinuxManagedProjectFolder.IsSupported) return;
        var home = Directory.CreateTempSubdirectory("libercode-managed-home-");
        try
        {
            const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            var app = Directory.CreateDirectory(Path.Combine(home.FullName, ".libercode"), privateMode);
            var database = Path.Combine(app.FullName, "libercode.db");
            File.WriteAllText(database, "");
            File.SetUnixFileMode(database, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var outside = Directory.CreateDirectory(Path.Combine(home.FullName, "outside"), privateMode);
            var root = Path.Combine(app.FullName, LinuxManagedProjectFolder.RootDirectoryName);
            Directory.CreateSymbolicLink(root, outside.FullName);
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, "new-project", home.FullName));
            Assert.Empty(outside.EnumerateFileSystemInfos());
            Directory.Delete(root);
            Directory.CreateDirectory(root, privateMode);
            Directory.CreateSymbolicLink(Path.Combine(root, "new-project"), outside.FullName);
            Assert.Null(LinuxManagedProjectFolder.TryCreateForHome(database, "new-project", home.FullName));
            Assert.NotNull(new DirectoryInfo(Path.Combine(root, "new-project")).LinkTarget);
            Assert.Empty(outside.EnumerateFileSystemInfos());
        }
        finally { home.Delete(recursive: true); }
    }
}
