using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalPullRequestLinkedThreadSummaryTests
{
    private const string Project = "fixture";
    private const string Url = "https://github.com/acme/web/pull/7";
    private static readonly ModelSelection Selection = new("test", ProviderDriverKind.Codex, "fixture", "");
    private static readonly ThreadUiState Ordinary = new(false, false, false, null, false, null, null, null);

    [Fact]
    public void ExactSameProjectGitHubIdentityReturnsRealActiveSettledAndArchivedTitlesInActivityOrder()
    {
        using var f = new Fixture();
        var active = f.Add("Active");
        var settled = f.Add("Settled");
        var auto = f.Add("Automatic settled");
        var archived = f.Add("Archived");
        var deleted = f.Add("Deleted");
        var dismissed = f.Add("Dismissed");
        foreach (var thread in new[] { active, settled, auto, archived, deleted, dismissed })
            Assert.True(f.Store.SetLocalPullRequestLink(Project, thread.ThreadId, Url, true));
        var otherRepo = f.Add("Other repository");
        var otherNumber = f.Add("Other number");
        var otherProject = f.Add("Other project", "elsewhere");
        Assert.True(f.Store.SetLocalPullRequestLink(Project, otherRepo.ThreadId, Url.Replace("acme/web", "acme/api"), true));
        Assert.True(f.Store.SetLocalPullRequestLink(Project, otherNumber.ThreadId, Url.Replace("/7", "/8"), true));
        Assert.True(f.Store.SetLocalPullRequestLink("elsewhere", otherProject.ThreadId, Url, true));
        Assert.True(f.Store.SetLocalPullRequestLink(Project, dismissed.ThreadId, Url, false));
        f.Store.DeleteThread(deleted.ThreadId);
        var side = Assert.IsType<ThreadRecord>(f.Store.CreateLocalSideChat(active.ThreadId, Project, "Private side",
            Selection, active.RuntimeMode, active.InteractionMode));
        Assert.False(f.Store.SetLocalPullRequestLink(Project, side.ThreadId, Url, true));
        f.Raw("INSERT INTO local_issue_thread_links VALUES($arg,'github.com','acme/web','7',$id);", side.ThreadId, "github\u001fpull-request");
        f.Store.WriteThreadUiStates([
            new(settled.ThreadId, Ordinary with { IsSettled = true, SettledAt = DateTimeOffset.UtcNow }),
            new(auto.ThreadId, Ordinary with { IsSettled = true, AutoSettleEnabled = true, SettledAt = DateTimeOffset.UtcNow }),
            new(archived.ThreadId, Ordinary with { IsSettled = true, IsArchived = true, SettledAt = DateTimeOffset.UtcNow })
        ]);
        // Deliberately vary offsets; chronological order, not string sorting.
        f.Activity(active.ThreadId, "2026-09-01T16:00:00+08:00");
        f.Activity(settled.ThreadId, "2026-09-01T03:00:00-04:00");
        f.Activity(auto.ThreadId, "2026-09-01T08:00:00+01:00");
        f.Activity(archived.ThreadId, "2026-09-02T00:00:00Z");
        f.Raw("UPDATE thread_ui_state SET archived_at=$arg WHERE thread_id=$id;", archived.ThreadId, "2026-09-03T00:00:00Z");
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(f.Path);
        var result = reader.ReadLocalPullRequestLinkedThreadSummaries(Project, Url);
        var tied = new[] { settled, auto }.OrderBy(thread => thread.ThreadId, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { archived.ThreadId, active.ThreadId, tied[0].ThreadId, tied[1].ThreadId },
            result.Threads.Select(thread => thread.ThreadId));
        Assert.Equal(new[] { archived.Title, active.Title, tied[0].Title, tied[1].Title },
            result.Threads.Select(thread => thread.Title));
        Assert.False(result.HasMore);
        Assert.True(result.Threads[0].Archived);
        Assert.True(result.Threads[0].Settled);
        Assert.Equal(DateTimeOffset.Parse("2026-09-03T00:00:00Z"), result.Threads[0].ArchivedAt);
        Assert.False(result.Threads[1].Settled);
        Assert.All(result.Threads.Skip(1), row => { Assert.False(row.Archived); Assert.Null(row.ArchivedAt); });
        Assert.All(result.Threads.Skip(2), row => Assert.True(row.Settled));
        // Existing search authorization deliberately differs; never widened.
        Assert.True(reader.FindLocalPullRequestThreadIds(Url, Project).SetEquals(
            [active.ThreadId, settled.ThreadId, auto.ThreadId, otherProject.ThreadId]));
        Assert.True(reader.IsLocalPullRequestDismissed(Project, dismissed.ThreadId, Url));
    }

    [Fact]
    public void CorruptOrNonOrdinaryIdentityAndDismissalConflictAreNotProjected()
    {
        using var f = new Fixture();
        var valid = f.Add("Valid");
        var imported = f.Add("Imported");
        var delegated = f.Add("Delegated");
        var mismatch = f.Add("Mismatched title");
        var malformed = f.Add("Malformed payload");
        var dismissed = f.Add("Conflicting dismissal");
        var unknownState = f.Add("Invalid metadata status");
        var hugeTitle = f.Add(new string('x', 5000));
        var hidden = f.Add("Hidden tagged summary");
        var safeSimilarTag = f.Add("Similar tag is not hidden");
        var bidi = f.Add("Spoof\u202e title");
        var control = f.Add("Hidden\u0001 control");
        var replacement = f.Add("Invalid\ufffd replacement");
        foreach (var thread in new[] { valid, imported, delegated, mismatch, malformed, dismissed, unknownState, hugeTitle,
                     hidden, safeSimilarTag, bidi, control, replacement })
            Assert.True(f.Store.SetLocalPullRequestLink(Project, thread.ThreadId, Url, true));
        f.Raw("UPDATE threads SET payload_json=json_set(payload_json,'$.importedConversation',json('{}')) WHERE thread_id=$id;", imported.ThreadId);
        f.Raw("INSERT INTO delegated_tasks(task_id,parent_id,child_id,payload_json) VALUES('fixture','parent',$id,'{}');", delegated.ThreadId);
        f.Raw("UPDATE threads SET title='Conflicting title' WHERE thread_id=$id;", mismatch.ThreadId);
        f.Raw("UPDATE threads SET payload_json='invalid-json' WHERE thread_id=$id;", malformed.ThreadId);
        f.Raw("INSERT INTO local_issue_thread_links VALUES($arg,'github.com','acme/web','7',$id);", dismissed.ThreadId,
            "github\u001fpull-request-dismissed");
        f.Store.WriteThreadUiStates([new(unknownState.ThreadId, Ordinary)]);
        f.Raw("UPDATE thread_ui_state SET is_settled=2 WHERE thread_id=$id;", unknownState.ThreadId);
        Assert.Equal(ThreadTagChange.Applied, f.Store.SetThreadTag(hidden.ThreadId, "private", true));
        Assert.Equal(ThreadTagChange.Applied, f.Store.SetThreadTag(safeSimilarTag.ThreadId, "private-note", true));
        f.Store.WriteSetting("workspace.sidebar.hidden-thread-tags", "private");
        Assert.Equal(new[] { valid.ThreadId, safeSimilarTag.ThreadId }.OrderBy(id => id, StringComparer.Ordinal),
            f.Store.ReadLocalPullRequestLinkedThreadSummaries(Project, Url).Threads.Select(row => row.ThreadId)
                .OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void SnapshotCapsRowsAndTitleWithoutSplittingSurrogateOrChangingExistingSearch()
    {
        using var f = new Fixture();
        var title = new string('a', 254) + "🙂" + new string('z', 40);
        var latest = f.Add(title);
        Assert.True(f.Store.SetLocalPullRequestLink(Project, latest.ThreadId, Url, true));
        f.Activity(latest.ThreadId, "2099-01-01T00:00:00Z");
        for (var i = 0; i < 100; i++)
        {
            var other = f.Add("Other " + i);
            Assert.True(f.Store.SetLocalPullRequestLink(Project, other.ThreadId, Url, true));
        }
        var result = f.Store.ReadLocalPullRequestLinkedThreadSummaries(Project, Url);
        Assert.True(result.HasMore);
        Assert.Equal(100, result.Threads.Count);
        Assert.Equal(latest.ThreadId, result.Threads[0].ThreadId);
        Assert.Equal(new string('a', 254) + "…", result.Threads[0].Title);
        Assert.Equal(title, f.Store.GetThread(latest.ThreadId)!.Title);
        Assert.Equal(101, f.Store.FindLocalPullRequestThreadIds(Url, Project).Count);
    }

    [Theory]
    [InlineData("#7")]
    [InlineData("https://github.com/acme/web/pull/07")]
    [InlineData("https://github.com/acme/web/pull/7?x=1")]
    [InlineData("https://github.com/acme/web/issues/7")]
    [InlineData("https://example.invalid/acme/web/pull/7")]
    public void BareOrNonCanonicalIdentityDoesNotGrantSummaryRead(string target)
    {
        using var f = new Fixture();
        var owner = f.Add("Owner");
        Assert.True(f.Store.SetLocalPullRequestLink(Project, owner.ThreadId, Url, true));
        Assert.Empty(f.Store.ReadLocalPullRequestLinkedThreadSummaries(Project, target).Threads);
        Assert.Empty(f.Store.ReadLocalPullRequestLinkedThreadSummaries("other", Url).Threads);
        Assert.Equal(owner.ThreadId, Assert.Single(f.Store.ReadLocalPullRequestLinkedThreadSummaries(Project, Url).Threads).ThreadId);
    }

    [Theory]
    [InlineData("remote")]
    [InlineData("archived")]
    [InlineData("invalid-json")]
    public void ProjectMustRemainLocalUnarchivedAndValid(string kind)
    {
        using var f = new Fixture();
        var owner = f.Add("Owner");
        Assert.True(f.Store.SetLocalPullRequestLink(Project, owner.ThreadId, Url, true));
        f.Store.WriteSetting(ProjectConfiguration.SettingKey(Project), kind switch
        {
            "remote" => new ProjectConfiguration { RemoteHost = "remote" }.Serialize(),
            "archived" => new ProjectConfiguration { Archived = true }.Serialize(),
            _ => "invalid-json"
        });
        Assert.Empty(f.Store.ReadLocalPullRequestLinkedThreadSummaries(Project, Url).Threads);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lc-pr-linked-summaries-");
        public string Path { get; }
        public SqliteOrchestrationEngine Store { get; }
        internal Fixture()
        {
            Path = System.IO.Path.Combine(_root.FullName, "fixture.sqlite");
            Store = new SqliteOrchestrationEngine(Path);
        }
        internal ThreadRecord Add(string title, string project = Project) => Store.CreateThread(project, "Fixture", title, Selection);
        internal void Activity(string id, string at) =>
            Raw("UPDATE threads SET updated_at=$arg,payload_json=json_set(payload_json,'$.lastActivityAt',$arg) WHERE thread_id=$id;", id, at);
        internal void Raw(string text, string id, string? arg = null)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = text;
            command.Parameters.AddWithValue("$id", id);
            if (arg is not null) command.Parameters.AddWithValue("$arg", arg);
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        public void Dispose() { Store.Dispose(); _root.Delete(recursive: true); }
    }
}
