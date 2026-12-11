using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ShellPathProjectionTests
{
    [Fact]
    public void LinuxPathKeepsPreferredOrderAndLiteralSpacesWithoutPassingRelativeOrMalformedEntries()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.Equal("/opt/homebrew/bin:/usr/bin:/Users/test/.local/bin",
            ProviderSetup.BuildSearchPath("/opt/homebrew/bin:/usr/bin", ["/Users/test/.local/bin", "/usr/bin"], _ => true));
        Assert.Equal("/opt/bin :/opt/bin:/usr/bin",
            ProviderSetup.BuildSearchPath("/opt/bin :/opt/bin:.:rel:/fixture\nbad::/opt/bin ", ["/opt/bin ", "/usr/bin"]));
    }

    [Fact]
    public void ProviderSearchPathAddsOnlyExistingFallbackDirectoriesWithoutRemovingInheritedEntries()
    {
        var root = Directory.CreateTempSubdirectory("libercode-fallback-path-");
        try
        {
            var inheritedExisting = root.CreateSubdirectory("inherited").FullName;
            var inheritedMissing = Path.Combine(root.FullName, "inherited-missing");
            var extra = root.CreateSubdirectory("local bin").FullName;
            var missingFallback = Path.Combine(root.FullName, "missing-fallback");
            var fileFallback = Path.Combine(root.FullName, "not-a-directory");
            File.WriteAllText(fileFallback, "fixture");
            var inherited = string.Join(Path.PathSeparator, inheritedMissing, inheritedExisting, inheritedExisting);
            var actual = ProviderSetup.BuildSearchPath(inherited, [missingFallback, fileFallback, extra, inheritedExisting]);
            Assert.Equal(new[] { inheritedMissing, inheritedExisting, extra },
                actual.Split(Path.PathSeparator));

            Directory.CreateDirectory(missingFallback);
            var afterInstall = ProviderSetup.BuildSearchPath(inherited, [missingFallback, fileFallback, extra]);
            Assert.Equal(new[] { inheritedMissing, inheritedExisting, missingFallback, extra },
                afterInstall.Split(Path.PathSeparator));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void LinuxResolverSkipsNonExecutableAndMissingEntriesAndObservesNewFilesWithoutStartingThem()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory("libercode-shell-path-fixture-");
        try
        {
            var first = folder.CreateSubdirectory("first ").FullName;
            var second = folder.CreateSubdirectory("second").FullName;
            const string name = "audit-command";
            var early = Path.Combine(first, name);
            var fallback = Path.Combine(second, name);
            var path = ProviderSetup.BuildSearchPath(first + ":" + second, []);
            Assert.Null(ProviderSetup.FindCommand(name, path));

            // These are inert data files; tests inspect path/mode only.
            File.WriteAllText(early, "inert metadata fixture");
            File.SetUnixFileMode(early, UnixFileMode.UserRead);
            File.WriteAllText(fallback, "inert metadata fixture");
            File.SetUnixFileMode(fallback, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Equal(fallback, ProviderSetup.FindCommand(name, path));

            File.SetUnixFileMode(early, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Equal(early, ProviderSetup.FindCommand(name, path));
            File.Delete(early);
            File.CreateSymbolicLink(early, Path.Combine(first, "missing"));
            Assert.Equal(fallback, ProviderSetup.FindCommand(name, path));
            Assert.Null(ProviderSetup.FindCommand("lacks matching file & only text", path));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void LocalNativeLaunchProjectsWindowsSpellingAndLiteralArgumentValuesWithoutExpansion()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory("libercode-literal-native-arguments-");
        try
        {
            var path = Path.Combine(folder.FullName, "native fixture");
            File.WriteAllText(path, "inert metadata fixture");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var home = Path.Combine(folder.FullName, "private fixture home");
            var instance = new ProviderInstanceInfo("literal-fixture", ProviderDriverKind.Codex, "Fixture", "", false, false, [],
                new ProviderConfiguration(BinaryPath: path, HomePath: home,
                    LaunchArguments: """--label "hello & goodbye" --literal "%PATH%" --folder "C:\Words With Space" """));
            var launch = Assert.IsType<ProviderLaunch>(new ProviderSetup(folder.FullName).CreateLaunch(instance, "", forTurn: true));
            var start = ProviderSetup.StartInfo(launch, [], workingDirectory: folder.FullName);
            Assert.Equal(path, start.FileName);
            Assert.Equal(home, start.Environment["CODEX_HOME"]);
            Assert.Contains("--label", start.ArgumentList);
            Assert.Contains("hello & goodbye", start.ArgumentList);
            Assert.Contains("%PATH%", start.ArgumentList);
            Assert.Contains(@"C:\Words With Space", start.ArgumentList);
            Assert.All(start.Environment["PATH"]!.Split(Path.PathSeparator), part => Assert.True(Path.IsPathFullyQualified(part)));
            Assert.False(start.UseShellExecute);
        }
        finally { folder.Delete(recursive: true); }
    }
}
