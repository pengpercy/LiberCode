using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

[Collection("Managed worktree integration")]
public sealed class WorktreeRepositorySelectionTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("libercode-selection-");

    [Fact]
    public async Task MissingExplicitRepositoryNeverFallsBackToProjectGitRoot()
    {
        var project = await InitAsync("project", "root");
        var selected = await InitAsync("project/selected", "secondary");
        Directory.Move(selected, Path.Combine(project, "moved"));
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(selected, "Selected")] };
        var called = false;

        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, settings, null, "fixture-missing", "main", default, _ => called = true,
            Selected(selected)));

        Assert.Contains("no longer available", error.Message);
        Assert.False(called);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-missing"));
    }

    [Fact]
    public async Task MarkerDirectoryCannotStandInForAnIndependentGitRoot()
    {
        var project = await InitAsync("project", "root");
        var selected = _temp.CreateSubdirectory("project/selected").FullName;
        Directory.CreateDirectory(Path.Combine(selected, ".git"));
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(selected, "Selected")] };
        var called = false;

        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, settings, null, "fixture-marker", "main", default, _ => called = true,
            Selected(selected)));

        Assert.Contains("no longer an independent Git checkout", error.Message);
        Assert.False(called);
        Assert.False(Directory.Exists(storage));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-marker"));
    }

    [Fact]
    public async Task PrimaryAndItsLinkedCheckoutCannotClaimSameWorkspaceBranch()
    {
        var project = await InitAsync("project", "root");
        var linked = Path.Combine(_temp.FullName, "linked");
        await Git(project, "worktree", "add", "-b", "linked-fixture", linked);
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var settings = new ProjectConfiguration { Folders = [new(linked, "Linked checkout")] };
        var baselines = await Git(project, "worktree", "list", "--porcelain");
        var called = false;

        var error = await Assert.ThrowsAsync<IOException>(() => new ManagedProjectWorktrees(storage).CreateAsync(
            project, settings, null, "fixture-shared", null, default, _ => called = true, Selected(linked)));

        Assert.Contains("share one Git repository", error.Message);
        Assert.False(called);
        Assert.False(Directory.Exists(storage));
        Assert.Equal(baselines, await Git(project, "worktree", "list", "--porcelain"));
        Assert.Equal("", await Git(project, "branch", "--list", "fixture-shared"));
    }

    [Fact]
    public async Task ExplicitDistinctTargetsUseTheirOwnGitRootsWithoutIncludingOtherDiscoveredRepo()
    {
        var project = await InitAsync("project", "root");
        var selected = await InitAsync("project/selected", "secondary");
        var excluded = await InitAsync("project/excluded", "not selected");
        var storage = Path.Combine(_temp.FullName, "worktrees");
        var workspace = await new ManagedProjectWorktrees(storage).CreateAsync(
            project, new(), null, "fixture-distinct", "main", default, selectedRepositories: Selected(selected));

        Assert.Equal(new[] { project, selected }, workspace.Checkouts.Select(item => item.Source));
        Assert.Equal("root", await File.ReadAllTextAsync(Path.Combine(workspace.Checkouts[0].Path, "content.txt")));
        Assert.Equal("secondary", await File.ReadAllTextAsync(Path.Combine(workspace.Checkouts[1].Path, "content.txt")));
        Assert.False(Directory.Exists(Path.Combine(workspace.ProjectPath, "excluded")));
        Assert.Equal("", await Git(excluded, "branch", "--list", "fixture-distinct"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EligibilityUsesMachinePathComparerNotCallerComparer(bool caseSensitive)
    {
        var comparer = caseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        Assert.Equal(caseSensitive, WorktreeRepositorySelection.HasMissingRepository(["/work/Repo"],
            ["/work/repo"], comparer));
        Assert.False(WorktreeRepositorySelection.HasMissingRepository([], [], comparer));
    }

    private static HashSet<string> Selected(string path) => new(ProjectMachine.Local.PathComparer) { path };

    private async Task<string> InitAsync(string path, string content)
    {
        var folder = _temp.CreateSubdirectory(path).FullName;
        await Git(folder, "init", "-b", "main");
        await Git(folder, "config", "user.name", "Fixture");
        await Git(folder, "config", "user.email", "fixture@example.invalid");
        await Git(folder, "config", "commit.gpgsign", "false");
        await Git(folder, "config", "core.hooksPath", Path.Combine(folder, ".no-hooks"));
        await File.WriteAllTextAsync(Path.Combine(folder, "content.txt"), content);
        await Git(folder, "add", "content.txt");
        await Git(folder, "commit", "-m", "fixture");
        return folder;
    }

    private static async Task<string> Git(string directory, params string[] args)
    {
        var result = await ProjectMachine.Local.RunAsync(directory, "git", args, CancellationToken.None);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.Trim();
    }

    public void Dispose() => _temp.Delete(recursive: true);
}
