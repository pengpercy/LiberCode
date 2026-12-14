using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MacWebStormBundleTests
{
    [Fact]
    public async Task VersionedBundleUsesSeparateProjectAndSourceArgumentsAndZeroBasedColumn()
    {
        if (OperatingSystem.IsWindows()) return;
        using var home = new Installation();
        home.Install("WebStorm 2026.1.app");
        var executable = home.Install("WebStorm 2026.2.app");
        home.Install("WebStorm 2026.3 copy.app");
        var selected = await home.Discover();
        Assert.NotNull(selected);
        var start = await selected.PrepareAsync(home.Root, home.Source, 12, 4, default);
        Assert.NotNull(start);
        Assert.False(start.UseShellExecute);
        Assert.Equal(executable, start.FileName);
        Assert.Equal(new[] { home.Root, "--line", "12", "--column", "3", home.Source }, start.ArgumentList);
        var folder = await selected.PrepareAsync(home.Root, null, null, null, default);
        Assert.NotNull(folder);
        Assert.Equal(home.Root, Assert.Single(folder.ArgumentList));
    }

    [Fact]
    public async Task RejectsLinksAndNonExecutableOrReplacedLaunchers()
    {
        if (OperatingSystem.IsWindows()) return;
        using var home = new Installation();
        var linked = home.Install("NotWebStorm.app");
        Directory.CreateSymbolicLink(Path.Combine(home.Apps, "WebStorm 2026.3.app"), Path.Combine(home.Apps, "NotWebStorm.app"));
        var executable = home.Install("WebStorm 2026.2.app");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead);
        Assert.Null(await home.Discover());
        File.Delete(executable);
        File.CreateSymbolicLink(executable, linked);
        Assert.Null(await home.Discover());
        File.Delete(executable);
        home.Install("WebStorm 2026.2.app");
        var applicationsMode = File.GetUnixFileMode(home.Apps);
        File.SetUnixFileMode(home.Apps, applicationsMode | UnixFileMode.GroupWrite);
        Assert.Null(await home.Discover());
        File.SetUnixFileMode(home.Apps, applicationsMode);
        var selected = await home.Discover();
        Assert.NotNull(selected);
        File.Move(executable, executable + ".old");
        home.Install("WebStorm 2026.2.app");
        Assert.Null(await selected.PrepareAsync(home.Root, home.Source, 12, 4, default));
    }

    [Fact]
    public async Task RefusesOutOfProjectOrLinkedSourceAndInvalidLocations()
    {
        if (OperatingSystem.IsWindows()) return;
        using var home = new Installation();
        home.Install("WebStorm 2026.2.app");
        var selected = await home.Discover();
        Assert.NotNull(selected);
        var outside = Path.Combine(home.Apps, "file.ts");
        File.WriteAllText(outside, "outside");
        Assert.Null(await selected.PrepareAsync(home.Root, outside, 12, 4, default));
        Assert.Null(await selected.PrepareAsync(home.Root, home.Source, null, 4, default));
        Assert.Null(await selected.PrepareAsync(home.Root, home.Source, 12, 0, default));
        File.Delete(home.Source);
        File.CreateSymbolicLink(home.Source, outside);
        Assert.Null(await selected.PrepareAsync(home.Root, home.Source, 12, 4, default));
    }

    private sealed class Installation : IDisposable
    {
        private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("lc-versioned-");
        public string Apps { get; }
        public string Root { get; }
        public string Source => Path.Combine(Root, "file.ts");
        public Installation()
        {
            Apps = _home.CreateSubdirectory("Applications").FullName;
            Root = _home.CreateSubdirectory("workspace with spaces").FullName;
            File.WriteAllText(Source, "local");
        }
        public string Install(string bundle)
        {
            var dir = Directory.CreateDirectory(Path.Combine(Apps, bundle, "Contents", "MacOS"));
            var file = Path.Combine(dir.FullName, "webstorm");
            File.WriteAllText(file, "#!/bin/sh\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            return file;
        }

        public Task<MacWebStormBundle?> Discover() => MacWebStormBundle.DiscoverAsync(_home.FullName, default);
        public void Dispose() => _home.Delete(recursive: true);
    }
}
