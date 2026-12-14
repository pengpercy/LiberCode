using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalProjectRegistrationTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-local-registration-");
    private string FileName => Path.Combine(_fixture.FullName, "registration.db");
    private string Root => Path.Combine(_fixture.FullName, "project");
    private static string Id() => Guid.NewGuid().ToString("N");

    [Fact]
    public void StaleCreateReturnsTheOwnerAndRootWithoutRewritingEitherDraft()
    {
        using var owner = new SqliteOrchestrationEngine(FileName);
        using var stale = new SqliteOrchestrationEngine(FileName);
        Assert.Empty(stale.ReadProjectLocations());
        owner.WriteSettings([("project.location:project-existing", Root),
            ("project.location:source", Path.Combine(_fixture.FullName, "source"))]);
        var first = owner.WriteProjectComposerDraft("project-existing", "keep first", null);
        var second = stale.WriteProjectComposerDraft("source", "keep second", null);
        Assert.NotNull(first);
        Assert.NotNull(second);
        var before = owner.ReadProjectLocations().ToArray();
        Assert.False(stale.TryRegisterLocalProject(Id(), Path.Combine(Root, "."), out var error));
        var conflict = Assert.IsType<ProjectWorkspaceConflictError>(error);
        Assert.Equal("project-existing", conflict.ConflictingProjectId);
        Assert.Equal(Root, conflict.WorkspaceRoot);
        Assert.Equal($"Active project 'project-existing' already exists for workspace root '{Root}'.", conflict.Message);
        using var reopened = new SqliteOrchestrationEngine(FileName);
        Assert.Equal(before, reopened.ReadProjectLocations().ToArray());
        Assert.Equal(first, reopened.ReadProjectComposerDraft("project-existing")?.Revision);
        Assert.Equal(second, reopened.ReadProjectComposerDraft("source")?.Revision);
    }

    [Fact]
    public async Task CompetingConnectionsCommitOneOwnerAndReportTheSameWinner()
    {
        using var a = new SqliteOrchestrationEngine(FileName);
        using var b = new SqliteOrchestrationEngine(FileName);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(string Id, bool Created, ProjectWorkspaceConflictError? Error)> Add(SqliteOrchestrationEngine store)
        {
            var id = Id();
            await gate.Task;
            var created = store.TryRegisterLocalProject(id, Root, out var error);
            return (id, created, error);
        }
        var first = Add(a);
        var second = Add(b);
        gate.SetResult();
        var results = await Task.WhenAll(first, second);
        var winner = Assert.Single(results, item => item.Created);
        var other = Assert.Single(results, item => !item.Created);
        Assert.Null(winner.Error);
        Assert.Equal(new ProjectWorkspaceConflictError(winner.Id, Root), other.Error);
        var row = Assert.Single(b.ReadProjectLocations());
        Assert.Equal(winner.Id, row.Key);
        Assert.Equal(Root, row.Value);
    }

    [Fact]
    public void ArchivedProjectKeepsItsRootUntilRemoved()
    {
        using var store = new SqliteOrchestrationEngine(FileName);
        var archived = new ProjectConfiguration { Archived = true }.Serialize();
        store.WriteSettings([("project.location:reserved", Root + Path.DirectorySeparatorChar),
            (ProjectConfiguration.SettingKey("reserved"), archived)]);
        Assert.False(store.TryRegisterLocalProject(Id(), Root, out var error));
        Assert.Equal(new ProjectWorkspaceConflictError("reserved", Root), error);
        Assert.Equal(archived, store.ReadSetting(ProjectConfiguration.SettingKey("reserved")));
        store.DeleteProjects(["reserved"]);
        Assert.True(store.TryRegisterLocalProject(Id(), Root, out var cleared));
        Assert.Null(cleared);
    }

    [Fact]
    public void RemoteAndLocalMayShareSpellingButTwoLocalRegistrationsMayNot()
    {
        using var store = new SqliteOrchestrationEngine(FileName);
        store.WriteSettings([("project.location:remote", Root),
            (ProjectConfiguration.SettingKey("remote"), new ProjectConfiguration { RemoteHost = "fixture" }.Serialize())]);
        var local = Id();
        Assert.True(store.TryRegisterLocalProject(local, Root, out var none));
        Assert.Null(none);
        Assert.False(store.TryRegisterLocalProject(Id(), Root, out var error));
        Assert.Equal(new ProjectWorkspaceConflictError(local, Root), error);
        Assert.Equal(2, store.ReadProjectLocations().Count);
    }

    [Fact]
    public void UnreadableMatchingSettingsNeverAuthorizeAnotherRegistration()
    {
        using var store = new SqliteOrchestrationEngine(FileName);
        var key = ProjectConfiguration.SettingKey("opaque");
        store.WriteSetting("project.location:opaque", Root);
        foreach (var raw in new[] { "", "null", "{", "{\"remoteHost\":42}", new string(' ', 262144) + "{}" })
        {
            store.WriteSetting(key, raw);
            Assert.False(store.TryRegisterLocalProject(Id(), Root, out var conflict));
            Assert.Null(conflict);
            Assert.Equal(raw, store.ReadSetting(key));
            Assert.Single(store.ReadProjectLocations());
        }
        Assert.True(store.TryRegisterLocalProject(Id(), Path.Combine(_fixture.FullName, "other"), out _));
    }

    [Fact]
    public void ExistingIdentityCannotBeRepointedAndDistinctFoldersRemainAvailable()
    {
        using var store = new SqliteOrchestrationEngine(FileName);
        var id = Id();
        var other = Path.Combine(_fixture.FullName, "another");
        Assert.True(store.TryRegisterLocalProject(id, Root, out _));
        Assert.False(store.TryRegisterLocalProject(id, other, out _));
        Assert.Equal(Root, store.ReadProjectLocations()[id]);
        Assert.True(store.TryRegisterLocalProject(Id(), other, out _));
        Assert.Equal(2, store.ReadProjectLocations().Count);
    }

    [Fact]
    public void ExistingDuplicateOwnersAreNeverMergedReplacedOrExtended()
    {
        using var store = new SqliteOrchestrationEngine(FileName);
        store.WriteSettings([("project.location:first", Root), ("project.location:second", Root)]);
        var before = store.ReadProjectLocations().ToArray();
        Assert.False(store.TryRegisterLocalProject(Id(), Root, out var error));
        Assert.Null(error);
        Assert.Equal(before, store.ReadProjectLocations().ToArray());
    }

    [Fact]
    public void AFullInventoryDoesNotAuthorizeCreationFromAPartialScan()
    {
        using var store = new SqliteOrchestrationEngine(FileName);
        store.WriteSettings(Enumerable.Range(0, 4097).Select(i => ($"project.location:{i}", Path.Combine(Root, i.ToString()))));
        var id = Id();
        Assert.False(store.TryRegisterLocalProject(id, Root, out var error));
        Assert.Null(error);
        Assert.Null(store.ReadSetting("project.location:" + id));
    }

    public void Dispose() => _fixture.Delete(recursive: true);
}
