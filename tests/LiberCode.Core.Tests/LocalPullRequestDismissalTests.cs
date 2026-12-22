using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalPullRequestDismissalTests
{
    [Fact]
    public void SuccessfulUnlinkIsScopedAndRelinkingRemovesOnlyItsOwnDismissal()
    {
        const string project = "fixture-project";
        const string url = "https://github.com/example/repo/pull/7";
        const string equivalent = "https://github.com/EXAMPLE/Repo/pull/7";
        const string another = "https://github.com/other/repo/pull/7";
        var root = Directory.CreateTempSubdirectory("lc-pr-dismissal-");
        try
        {
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var model = new ModelSelection("fixture-codex", ProviderDriverKind.Codex, "fixture", "");
            var main = store.CreateThread(project, "Fixture A", "Primary", model).ThreadId;
            var other = store.CreateThread(project, "Fixture A", "Other conversation", model).ThreadId;
            var foreign = store.CreateThread("other-project", "Fixture B", "Other project", model).ThreadId;
            Assert.False(store.SetLocalPullRequestLink(project, main, url, false));
            Assert.False(peer.IsLocalPullRequestDismissed(project, main, url));
            Assert.True(store.SetLocalPullRequestLink(project, main, equivalent, true));
            Assert.True(store.SetLocalPullRequestLink(project, other, another, true));
            Assert.True(store.SetLocalPullRequestLink("other-project", foreign, url, true));
            Assert.False(peer.SetLocalPullRequestLink("other-project", main, url, false));
            Assert.False(peer.IsLocalPullRequestDismissed(project, main, url));

            Assert.True(store.SetLocalPullRequestLink(project, main, url, false));
            Assert.True(peer.IsLocalPullRequestDismissed(project, main, equivalent));
            Assert.False(peer.IsLocalPullRequestDismissed(project, main, another));
            Assert.False(peer.IsLocalPullRequestDismissed(project, other, url));
            Assert.False(peer.IsLocalPullRequestDismissed("other-project", foreign, url));
            Assert.False(peer.IsLocalPullRequestDismissed("other-project", main, url));
            Assert.False(peer.IsLocalPullRequestDismissed(project, main, "https://github.com/example/repo/issues/7"));
            Assert.Equal(foreign, Assert.Single(peer.FindLocalPullRequestThreadIds(url, project)));
            Assert.Equal(other, Assert.Single(peer.FindLocalPullRequestThreadIds("#7", project)));
            Assert.False(peer.SetLocalPullRequestLink(project, main, equivalent, false));
            Assert.True(store.IsLocalPullRequestDismissed(project, main, url));
            Assert.True(peer.SetLocalPullRequestLink(project, main, equivalent, true));
            Assert.False(store.IsLocalPullRequestDismissed(project, main, url));
            Assert.Contains(main, store.FindLocalPullRequestThreadIds(url, project));
            Assert.False(peer.SetLocalPullRequestLink(project, main, url, true));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
}
