using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerStashDeleteTests
{
    [Fact]
    public void DeletesOnlyTheNamedOwnersExactStashWithoutChangingDraft()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-delete-stash-");
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var owner = store.CreateThread("project", "Fixture", "Owner", selection).ThreadId;
            var other = store.CreateThread("project", "Fixture", "Other", selection).ThreadId;
            Stash(owner, "Delete this exact stash");
            Stash(other, "Keep the other stash");
            store.WriteComposerDraft(owner, "Unsent authored draft");
            var selected = Assert.Single(store.ListThreadComposerStash(owner));
            Assert.False(store.TryDeleteThreadComposerStashEntry(other, selected.Id, selected.Token));
            Assert.False(store.TryDeleteThreadComposerStashEntry(owner, selected.Id, Guid.NewGuid().ToString("N")));
            Assert.True(store.TryDeleteThreadComposerStashEntry(owner, selected.Id, selected.Token));
            Assert.False(store.TryDeleteThreadComposerStashEntry(owner, selected.Id, selected.Token));
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Empty(reopened.ListThreadComposerStash(owner));
            Assert.Equal("Keep the other stash", Assert.Single(reopened.ListThreadComposerStash(other)).Preview);
            Assert.Equal("Unsent authored draft", reopened.ReadComposerDraft(owner));
            Assert.Empty(reopened.ReadComposerQueue());

            void Stash(string thread, string body)
            {
                store.WriteComposerDraft(thread, body);
                Assert.True(store.TryStashComposerDraft(thread, body));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ArchivedOwnerCannotDeleteOrRestoreItsSelectedStashThroughAStaleWindow()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-archive-stash-");
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var owner = store.CreateThread("project", "Fixture", "Archive owner", selection).ThreadId;
            store.WriteComposerDraft(owner, "Keep archived stash");
            Assert.True(store.TryStashComposerDraft(owner, "Keep archived stash"));
            var selected = Assert.Single(store.ListThreadComposerStash(owner));
            using (var anotherWindow = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                anotherWindow.WriteThreadUiStates([new(owner,
                    new ThreadUiState(false, false, true, null, true, null, null, null) with { IsArchived = true })]);
            Assert.False(store.TryDeleteThreadComposerStashEntry(owner, selected.Id, selected.Token));
            Assert.Null(store.TryRestoreFullThreadComposerStashEntry(owner, selected.Id, selected.Token));
            Assert.Equal(selected.Id, Assert.Single(store.ListThreadComposerStash(owner)).Id);
            Assert.Null(store.ReadComposerDraft(owner));
        }
        finally { folder.Delete(recursive: true); }
    }
}
