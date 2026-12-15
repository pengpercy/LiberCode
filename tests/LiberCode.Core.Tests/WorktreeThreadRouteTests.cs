using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class WorktreeThreadRouteTests
{
    [Fact]
    public void ConfirmsOnlyTheSavedLocalProjectAndCurrentSourceAndDestination()
    {
        var fixture = Directory.CreateTempSubdirectory("branch-thread-route-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "route.db"));
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
            var project = fixture.CreateSubdirectory("project").FullName;
            var target = fixture.CreateSubdirectory("worktree-b").FullName;
            var selection = new ModelSelection("inert", ProviderDriverKind.Codex, "fixture", "");
            store.WriteSetting("project.location:p", project);
            var source = store.CreateThread("p", "Project", "Source", selection);
            var bound = store.CreateThread("p", "Project", "Bound", selection);
            var foreign = store.CreateThread("other", "Other", "Other", selection);
            var state = new ThreadUiState(false, false, false, null, false, null, "previous", target);
            peer.WriteThreadUiStates([new(bound.ThreadId, state)]);
            bool Confirm(string id) => store.ConfirmsWorktreeThreadRoute("p", project, source.ThreadId, project, "main", id, target, "previous");

            Assert.True(Confirm(bound.ThreadId));
            peer.WriteThreadUiStates([new(foreign.ThreadId, state)]);
            Assert.False(Confirm(foreign.ThreadId));
            Assert.False(Confirm(bound.ThreadId));
            peer.WriteThreadUiStates([new(foreign.ThreadId, state with { WorktreePath = null, Branch = null })]);
            peer.WriteThreadUiStates([new(bound.ThreadId, state with { Branch = "another" })]);
            Assert.False(Confirm(bound.ThreadId));
            peer.WriteThreadUiStates([new(bound.ThreadId, state), new(source.ThreadId, state with { WorktreePath = project + "-other" })]);
            Assert.False(Confirm(bound.ThreadId));
            peer.WriteThreadUiStates([new(source.ThreadId, state with { WorktreePath = project, Branch = "stale" })]);
            Assert.False(Confirm(bound.ThreadId));
            peer.WriteThreadUiStates([new(source.ThreadId, state with { WorktreePath = null, Branch = null })]);
            Assert.True(Confirm(bound.ThreadId));
            peer.WriteSetting("project.settings:p", new ProjectConfiguration { RemoteHost = "elsewhere" }.Serialize());
            Assert.False(Confirm(bound.ThreadId));
            peer.WriteSetting("project.settings:p", new ProjectConfiguration { Archived = true }.Serialize());
            Assert.False(Confirm(bound.ThreadId));
            peer.WriteSetting("project.settings:p", new ProjectConfiguration().Serialize());
            peer.WriteSetting("project.location:p", target);
            Assert.False(Confirm(bound.ThreadId));
            Assert.Equal(state, store.ReadThreadUiStates()[bound.ThreadId]);
            Assert.Equal(3, store.ListThreads().Count);
        }
        finally { fixture.Delete(recursive: true); }
    }
}
