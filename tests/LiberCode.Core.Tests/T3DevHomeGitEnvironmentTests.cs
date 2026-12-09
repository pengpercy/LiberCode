using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3DevHomeGitEnvironmentTests
{
    [Fact]
    public async Task NativeWorkspaceFindsExactNestedLinkedRootAndIndependentCheckoutIdentity()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new TemporaryRepositories();
        var main = await fixture.InitializeAsync("primary");
        var linked = Path.Combine(fixture.Root, "linked");
        await fixture.GitAsync(main, "worktree", "add", "--quiet", "-b", "fixture-linked", linked);
        var nested = Directory.CreateDirectory(Path.Combine(linked, "apps", "web", "src")).FullName;
        var original = Directory.CreateDirectory(Path.Combine(main, "apps", "web", "src")).FullName;

        var service = new GitWorkspaceService();
        var identity = Assert.IsType<GitCheckoutIdentity>(await service.ReadCheckoutIdentityAsync(nested));
        Assert.Equal(linked, identity.CheckoutRoot);
        Assert.Equal("apps/web/src", identity.RelativePath);
        Assert.Equal("refs/heads/fixture-linked", (await service.ReadWorktreeOwnershipAsync(nested, default))?.Reference);
        Assert.Equal(Path.Combine(main, ".git"), await service.GetCommonGitDirectoryAsync(nested, default));
        var primary = Assert.IsType<GitCheckoutIdentity>(await service.ReadCheckoutIdentityAsync(original));
        Assert.Equal(main, primary.CheckoutRoot);
        Assert.Equal(identity.Repository, primary.Repository);
        Assert.NotEqual(ProjectConfiguration.LocalCheckoutWorkspaceKey(primary.CheckoutRoot),
            ProjectConfiguration.LocalCheckoutWorkspaceKey(identity.CheckoutRoot));
        Assert.True(Directory.Exists(Path.Combine(main, ".git")));
        Assert.True(File.Exists(Path.Combine(linked, ".git")));
        Assert.False(Directory.Exists(Path.Combine(linked, ".t3")));
    }

    [Fact]
    public async Task GitChildDiscardsInheritedRepositorySelectorsButKeepsEditorAndUsesItsOwnSyntheticCheckout()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new TemporaryRepositories();
        var selected = await fixture.InitializeAsync("selected");
        var other = await fixture.InitializeAsync("unrelated");
        var start = fixture.GitStart(selected, "rev-parse", "--show-toplevel");
        start.Environment["GIT_DIR"] = Path.Combine(other, ".git");
        start.Environment["GIT_WORK_TREE"] = other;
        start.Environment["GIT_COMMON_DIR"] = Path.Combine(other, ".git");
        start.Environment["GIT_INDEX_FILE"] = Path.Combine(other, ".git", "index");
        start.Environment["GIT_OBJECT_DIRECTORY"] = Path.Combine(other, ".git", "objects");
        start.Environment["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = Path.Combine(other, ".git", "objects");
        start.Environment["GIT_EDITOR"] = "true";

        ProjectMachine.ClearInheritedGitRepositorySelectors(start.Environment);
        Assert.DoesNotContain("GIT_DIR", start.Environment.Keys);
        Assert.DoesNotContain("GIT_WORK_TREE", start.Environment.Keys);
        Assert.DoesNotContain("GIT_COMMON_DIR", start.Environment.Keys);
        Assert.DoesNotContain("GIT_INDEX_FILE", start.Environment.Keys);
        Assert.DoesNotContain("GIT_OBJECT_DIRECTORY", start.Environment.Keys);
        Assert.DoesNotContain("GIT_ALTERNATE_OBJECT_DIRECTORIES", start.Environment.Keys);
        Assert.Equal("true", start.Environment["GIT_EDITOR"]);
        Assert.Equal("/dev/null", start.Environment["GIT_CONFIG_GLOBAL"]);
        var result = await ProjectMachine.RunProcessAsync(start, null, default);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(selected, result.StdOut.TrimEnd('\r', '\n'));
    }

    private sealed class TemporaryRepositories : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-native-devhome-");
        public string Root => _root.FullName;

        public async Task<string> InitializeAsync(string label)
        {
            var directory = _root.CreateSubdirectory(label).FullName;
            await GitAsync(directory, "init", "--quiet");
            await GitAsync(directory, "-c", "user.name=Fixture", "-c", "user.email=fixture@example.invalid",
                "-c", "commit.gpgsign=false", "-c", "core.hooksPath=.fixture-disabled-hooks",
                "commit", "--allow-empty", "-qm", "fixture");
            return directory;
        }

        public ProcessStartInfo GitStart(string directory, params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            start.Environment["GIT_TEMPLATE_DIR"] = _root.CreateSubdirectory("empty-template").FullName;
            foreach (var arg in args) start.ArgumentList.Add(arg);
            return start;
        }

        public async Task GitAsync(string directory, params string[] args)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var result = await ProjectMachine.RunProcessAsync(GitStart(directory, args), null, timeout.Token);
            Assert.True(result.ExitCode == 0, result.StdErr);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
