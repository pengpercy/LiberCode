using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalPullRequestLinkTests
{
    [Fact]
    public void ExactLocalLinksSurviveReopenAndAreRemovedWithTheirThread()
    {
        var root = Directory.CreateTempSubdirectory("libercode-linked-pr-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            var selection = new ModelSelection("test", ProviderDriverKind.Codex, "fixture", "");
            const string url = "https://github.com/pingdotgg/t3code/pull/10839";
            const string otherUrl = "https://github.com/different/repository/pull/10839";
            string target, other;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                target = store.CreateThread("fixture", "Fixture", "Implementation", selection).ThreadId;
                other = store.CreateThread("other", "Other", "Other work", selection).ThreadId;
                Assert.False(store.SetLocalPullRequestLink("other", target, url, true));
                Assert.False(store.SetLocalPullRequestLink("fixture", target, "#10839", true));
                Assert.False(store.SetLocalPullRequestLink("fixture", target, url + "?q=test", true));
                Assert.False(store.SetLocalPullRequestLink("fixture", target, url.Replace("/pull/", "/issues/"), true));
                Assert.True(store.SetLocalIssueThreadLink(target, "github", "github.com", "pingdotgg/t3code", "10839", true));
                Assert.Empty(store.FindLocalPullRequestThreadIds("#10839", "fixture"));
                Assert.True(store.SetLocalPullRequestLink("fixture", target, url, true));
                Assert.True(store.SetLocalPullRequestLink("other", other, otherUrl, true));
            }

            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            Assert.Equal(target, Assert.Single(reader.FindLocalPullRequestThreadIds("#10839", "fixture")));
            Assert.Equal(other, Assert.Single(reader.FindLocalPullRequestThreadIds("#10839", "other")));
            Assert.Equal(target, Assert.Single(reader.FindLocalPullRequestThreadIds(url, null)));
            Assert.Empty(reader.FindLocalPullRequestThreadIds("#10839", null));
            Assert.Empty(reader.FindLocalPullRequestThreadIds("#010839", "fixture"));
            Assert.False(reader.SetLocalPullRequestLink("other", target, url, false));
            Assert.True(reader.SetLocalPullRequestLink("fixture", target, url, false));
            Assert.Empty(reader.FindLocalPullRequestThreadIds(url, null));
            Assert.Single(reader.FindLocalIssueThreads("github", "github.com", "pingdotgg/t3code", "10839"));
            Assert.True(reader.SetLocalPullRequestLink("fixture", target, url, true));
            reader.WriteThreadUiStates([KeyValuePair.Create(target, new ThreadUiState(false, false, true, null, false, null, null, null))]);
            Assert.Empty(reader.FindLocalPullRequestThreadIds(url, null));
            reader.WriteSetting(ProjectConfiguration.SettingKey("other"), new ProjectConfiguration { RemoteHost = "remote" }.Serialize());
            Assert.Empty(reader.FindLocalPullRequestThreadIds(otherUrl, null));
            Assert.False(reader.SetLocalPullRequestLink("other", other, url, true));
            reader.DeleteThread(target);
            using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
            sql.Open();
            using var cmd = sql.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM local_issue_thread_links WHERE thread_id = $id";
            cmd.Parameters.AddWithValue("$id", target);
            Assert.Equal(0L, cmd.ExecuteScalar());
        }
        finally { root.Delete(recursive: true); }
    }
}
