using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

/// <summary>Native discovery and ownership subsets of TaskFolders.test.ts at 15a3ce8; no Git/layout execution.</summary>
public sealed class T3NativeTaskFolderScopesTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-t3-task-folders-");

    [Fact]
    public void WrapperFolderDiscoveryDistinguishesLocalTrackedNestedAndIgnoredPaths()
    {
        var wrapper = _fixture.CreateSubdirectory("wrapper");
        var api = wrapper.CreateSubdirectory(Path.Combine("services", "api"));
        api.CreateSubdirectory(".git"); // Synthetic marker; no Git command or repository.
        var web = wrapper.CreateSubdirectory("web");
        File.WriteAllText(Path.Combine(web.FullName, ".git"), "synthetic linked-checkout marker");
        var notes = wrapper.CreateSubdirectory("notes");
        var ignored = wrapper.CreateSubdirectory("ignored");
        ignored.CreateSubdirectory(".git");
        var sibling = _fixture.CreateSubdirectory("wrapper-neighbor");
        sibling.CreateSubdirectory(".git");
        File.WriteAllText(Path.Combine(wrapper.FullName, "t3.json"), """{"ignoreRepositories":["ignored"]}""");
        var file = Assert.IsType<ProjectFile>(ProjectFileResult.Read(wrapper.FullName).File);

        var settings = new ProjectConfiguration
        {
            Folders = [new(web.FullName, "Tracked linked marker"), new(notes.FullName, "Notes"), new(sibling.FullName, "Sibling")]
        };
        var folders = ProjectWorkspace.ListFolders(wrapper.FullName, settings, file);
        Assert.Contains(folders, folder => folder.Path == api.FullName && folder is { Source: "detected", IsRepository: true, Exists: true });
        Assert.Contains(folders, folder => folder.Path == web.FullName && folder is { Name: "Tracked linked marker", Source: "tracked", IsRepository: true });
        Assert.Contains(folders, folder => folder.Path == notes.FullName && folder is { Name: "Notes", IsRepository: false });
        Assert.Contains(folders, folder => folder.Path == sibling.FullName && folder is { Name: "Sibling", IsRepository: true });
        Assert.DoesNotContain(folders, folder => folder.Path == wrapper.FullName || folder.Path == ignored.FullName);
        Assert.True(ProjectWorkspace.ContainsFolder(wrapper.FullName, api.FullName));
        Assert.False(ProjectWorkspace.ContainsFolder(wrapper.FullName, sibling.FullName));

        var eligible = folders.Where(folder => folder.Exists && folder.IsRepository).Select(folder => folder.Path);
        Assert.False(WorktreeRepositorySelection.HasMissingRepository([web.FullName, sibling.FullName], eligible, ProjectWorkspace.PathComparer));
        Assert.True(WorktreeRepositorySelection.HasMissingRepository([ignored.FullName], eligible, ProjectWorkspace.PathComparer));
        Assert.True(WorktreeRepositorySelection.HasMissingRepository([notes.FullName], eligible, ProjectWorkspace.PathComparer));
    }

    [Fact]
    public async Task NativePathProbeDoesNotMistakeAContainedLinkOrPrefixNeighborForAnOwnedDestination()
    {
        var workspace = _fixture.CreateSubdirectory("workspace");
        var canonical = workspace.CreateSubdirectory("checkout");
        var sibling = _fixture.CreateSubdirectory("workspace-neighbor");
        var outsideLeaf = sibling.CreateSubdirectory("kept");
        var link = Path.Combine(workspace.FullName, "unowned-link");
        Directory.CreateSymbolicLink(link, sibling.FullName);
        var local = new ProjectMachine();

        await local.EnsureWorkspacePathAsync(workspace.FullName, canonical.FullName, default);
        Assert.True(ProjectWorkspace.ContainsFolder(workspace.FullName, link)); // Lexical is not ownership.
        await Assert.ThrowsAsync<IOException>(() =>
            local.EnsureWorkspacePathAsync(workspace.FullName, Path.Combine(link, "kept"), default));
        await Assert.ThrowsAsync<IOException>(() =>
            local.EnsureWorkspacePathAsync(workspace.FullName, outsideLeaf.FullName, default));
        Assert.True(outsideLeaf.Exists);
        Assert.NotNull(new DirectoryInfo(link).LinkTarget);
    }

    [Fact]
    public void NativeRegistrationRemainsExactWhileAWorkspaceTargetsItsDistinctLocalCheckout()
    {
        var project = _fixture.CreateSubdirectory("local-project");
        var storage = _fixture.CreateSubdirectory("managed");
        var wrapper = storage.CreateSubdirectory("workspace-fixture");
        var checkout = wrapper.CreateSubdirectory("checkout");
        var nested = checkout.CreateSubdirectory("src");
        var record = new ManagedProjectWorktree(wrapper.FullName, project.FullName, checkout.FullName,
            "fixture/branch", "base", [], []);
        using (var store = new SqliteOrchestrationEngine(Path.Combine(_fixture.FullName, "scope.db")))
            store.WriteManagedWorktree("synthetic-project", record);

        using var reopened = new SqliteOrchestrationEngine(Path.Combine(_fixture.FullName, "scope.db"));
        var saved = Assert.IsType<ManagedProjectWorktree>(reopened.ReadManagedWorktree(checkout.FullName));
        Assert.Equal(wrapper.FullName, saved.Root);
        Assert.Equal(project.FullName, saved.ProjectRoot);
        Assert.Single(reopened.ListManagedWorktrees("synthetic-project"));
        Assert.Empty(reopened.ListManagedWorktrees("other-project"));
        Assert.Null(reopened.ReadManagedWorktree(wrapper.FullName));
        Assert.Null(reopened.ReadManagedWorktree(nested.FullName));

        var exact = ThreadWorkspaceTarget.Resolve("fixture-thread", "synthetic-project", true, null,
            project.FullName, checkout.FullName, null, _fixture.FullName);
        Assert.Equal(checkout.FullName, exact.Path);
        Assert.True(exact.AllowsManagedWorktree(saved));
        Assert.False(exact.AllowsManagedWorktree(saved with { Host = "another-host" }));
        Assert.False(exact.AllowsManagedWorktree(saved with { ProjectPath = nested.FullName }));
        Assert.False(exact.CanContinueAt(exact with { ProjectRoot = nested.FullName }));
        Assert.False(exact.CanContinueAt(exact with { ProjectId = "other-project" }));
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
