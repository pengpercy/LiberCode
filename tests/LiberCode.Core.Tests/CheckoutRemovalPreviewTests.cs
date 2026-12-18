using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CheckoutRemovalPreviewTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("lc-checkout-removal-core-");
    private string DatabasePath => Path.Combine(_fixture.FullName, "fixture.db");
    private static readonly ModelSelection Model = new("fixture", ProviderDriverKind.Codex, "fixture-model", "");

    [Fact]
    public void CountsListedThreadsForExactRegisteredCheckoutOnly()
    {
        using var store = new SqliteOrchestrationEngine(DatabasePath);
        var checkoutPath = Path.Combine(_fixture.FullName, "checkout");
        var siblingPath = Path.Combine(_fixture.FullName, "sibling");
        var grouping = new ProjectConfiguration { CheckoutGrouping = "repository" }.Serialize();
        store.WriteSettings([
            ("project.location:checkout", checkoutPath),
            (ProjectConfiguration.SettingKey("checkout"), grouping),
            ("project.location:sibling", siblingPath),
            (ProjectConfiguration.SettingKey("sibling"), grouping)
        ]);
        var owner = store.CreateThread("checkout", "Same repository", "Listed", Model);
        var archived = store.CreateThread("checkout", "Same repository", "Archived", Model);
        store.WriteThreadUiStates([new(archived.ThreadId, new(false, false, true, null, true, null, null, null))]);
        Assert.NotNull(store.CreateLocalSideChat(owner.ThreadId, owner.ProjectId, "Side", Model,
            owner.RuntimeMode, owner.InteractionMode));
        var delegated = store.CreateThread("checkout", "Same repository", "Delegated", Model);
        var now = DateTimeOffset.UtcNow;
        store.WriteDelegatedTask(new("fixture-task", owner.ThreadId, delegated.ThreadId, "Delegated", Model,
            DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, now, now), writeChildStatus: false);
        store.CreateThread("sibling", "Same repository", "One sibling", Model);
        store.CreateThread("sibling", "Same repository", "Two sibling", Model);
        store.WriteComposerDraft(owner.ThreadId, "Preserve the local draft");

        var before = store.ListThreads().Select(thread => thread.ThreadId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(1, store.ReadLocalCheckoutListedThreadCount("checkout", checkoutPath));
        Assert.Equal(2, store.ReadLocalCheckoutListedThreadCount("sibling", siblingPath));
        Assert.Null(store.ReadLocalCheckoutListedThreadCount("checkout", siblingPath));
        Assert.Null(store.ReadLocalCheckoutListedThreadCount("sibling", checkoutPath));
        Assert.Equal(before, store.ListThreads().Select(thread => thread.ThreadId).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal("Preserve the local draft", store.ReadComposerDraft(owner.ThreadId));
    }

    [Fact]
    public void UnknownAndRemoteRegistrationsAreNotAnEmptyLocalCheckout()
    {
        using var store = new SqliteOrchestrationEngine(DatabasePath);
        var original = Path.Combine(_fixture.FullName, "before");
        var relocated = Path.Combine(_fixture.FullName, "after");
        store.CreateThread("unregistered", "Orphan", "Still not registered", Model);
        store.WriteSetting("project.location:empty", original);
        store.WriteSettings([
            ("project.location:remote", original),
            (ProjectConfiguration.SettingKey("remote"), new ProjectConfiguration { RemoteHost = "fixture-host" }.Serialize())
        ]);

        Assert.Null(store.ReadLocalCheckoutListedThreadCount("unregistered", original));
        Assert.Null(store.ReadLocalCheckoutListedThreadCount("remote", original));
        Assert.Equal(0, store.ReadLocalCheckoutListedThreadCount("empty", original));
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(DatabasePath);
        peer.WriteSetting("project.location:empty", relocated);
        Assert.Null(store.ReadLocalCheckoutListedThreadCount("empty", original));
        Assert.Equal(0, store.ReadLocalCheckoutListedThreadCount("empty", relocated));
        Assert.Equal(relocated, peer.ReadSetting("project.location:empty"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _fixture.Delete(recursive: true);
    }
}
