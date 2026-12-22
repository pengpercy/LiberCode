using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalIssuePickerLinkTests
{
    [Fact]
    public void ExplicitPickedThreadMustStillBeOrdinaryUnarchivedAndInTheExactLocalProject()
    {
        var fixture = Directory.CreateTempSubdirectory("issue-picker-links-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            var model = new ModelSelection("fixture", ProviderDriverKind.Claude, "fixture", "");
            var root = fixture.CreateSubdirectory("owned").FullName;
            store.WriteSetting("project.location:owned", root);
            store.WriteSetting(ProjectConfiguration.SettingKey("owned"), new ProjectConfiguration().Serialize());
            var release = store.CreateThread("owned", "Fixture", "Release notes", model);
            var deploy = store.CreateThread("owned", "Fixture", "Deploy fix", model);
            var other = store.CreateThread("other", "Other", "Release notes", model);
            var side = store.CreateLocalSideChat(release.ThreadId, "owned", "Side", model, release.RuntimeMode, release.InteractionMode);
            Assert.NotNull(side);
            store.WriteThreadUiStates([new(deploy.ThreadId, new(false, false, true, null, true, null, null, null))]);

            using var peer = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            bool Link(string id, string owner = "owned", string? path = null, string? title = null, string hidden = "") =>
                store.TryLinkUnarchivedLocalIssueThread(owner, path ?? root, id,
                    title ?? store.GetThread(id)!.Title, hidden, "linear", "issues.example.invalid", "eng", "ENG-7");

            Assert.True(SqliteOrchestrationEngine.IsValidLocalIssueIdentity("linear", "issues.example.invalid", "eng", "ENG-7"));
            Assert.False(SqliteOrchestrationEngine.IsValidLocalIssueIdentity("linear", "not a host", "eng", "ENG-7"));
            Assert.False(Link(deploy.ThreadId));
            Assert.False(Link(other.ThreadId));
            Assert.False(Link(side!.ThreadId));
            Assert.False(Link(release.ThreadId, path: fixture.FullName));
            Assert.Empty(store.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-7"));

            // A picker row can outlive another window's title/tag/delegation update.
            peer.RenameThread(release.ThreadId, "Renamed title");
            Assert.False(Link(release.ThreadId, title: "Release notes"));
            peer.RenameThread(release.ThreadId, "Release notes");
            peer.WriteSetting("workspace.sidebar.hidden-thread-tags", "private");
            Assert.False(Link(release.ThreadId)); // stale hidden filter settings
            Assert.Equal(ThreadTagChange.Applied, peer.SetThreadTag(release.ThreadId, "private", true));
            Assert.False(Link(release.ThreadId, hidden: "private")); // matching member even with current setting
            Assert.Equal(ThreadTagChange.Applied, peer.SetThreadTag(release.ThreadId, "private", false));
            peer.WriteSetting("workspace.sidebar.hidden-thread-tags", "");

            var parent = store.CreateThread("owned", "Fixture", "Parent", model);
            var delegated = store.CreateThread("owned", "Fixture", "Candidate before delegation", model);
            var task = new DelegatedTaskRecord("issue-fixture-task", parent.ThreadId, delegated.ThreadId, "fixture", model,
                DelegationIsolation.Shared, null, DelegatedTaskState.Running, null, DateTimeOffset.UnixEpoch, null);
            peer.WriteDelegatedTask(task);
            Assert.False(Link(delegated.ThreadId, title: "Candidate before delegation"));
            Assert.Empty(store.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-7"));

            // The current picker may have observed a candidate before the
            // durable project state changed in a second window.
            store.WriteSetting(ProjectConfiguration.SettingKey("owned"), new ProjectConfiguration { RemoteHost = "fixture.invalid" }.Serialize());
            Assert.False(Link(release.ThreadId));
            store.WriteSetting(ProjectConfiguration.SettingKey("owned"), new ProjectConfiguration { Archived = true }.Serialize());
            Assert.False(Link(release.ThreadId));
            store.WriteSetting(ProjectConfiguration.SettingKey("owned"), new ProjectConfiguration().Serialize());
            Assert.True(Link(release.ThreadId));
            Assert.False(Link(release.ThreadId)); // exact local idempotence
            Assert.Equal(release.ThreadId, Assert.Single(store.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-7")).ThreadId);

            // The existing direct-current action has its original association
            // semantics; the picker-specific archive guard must not change it.
            Assert.True(store.SetLocalIssueThreadLink(deploy.ThreadId, "linear", "issues.example.invalid", "eng", "ENG-8", true));
            Assert.Equal(deploy.ThreadId, Assert.Single(store.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-8")).ThreadId);
            Assert.All(store.ListThreads(), thread => Assert.Empty(thread.Turns));
            Assert.Empty(store.ReadComposerQueue());
        }
        finally { fixture.Delete(recursive: true); }
    }
}
