using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalPullRequestPaletteLinkTests
{
    private const string Github = "https://github.com/";
    private const string Exact = Github + "example/repo/pull/7";
    private const string SameNumberOtherRepo = Github + "other/repo/pull/7";
    private static readonly ModelSelection Selection = new("test", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void BareNumberKeepsRepositoryIdentityAndFullUrlOnlyMatchesTheExactLink()
    {
        var root = Directory.CreateTempSubdirectory("lc-pr-palette-links-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            string first, next, outside, ordinary;
            using (var writer = new SqliteOrchestrationEngine(path))
            {
                first = writer.CreateThread("p", "Fixture", "Linked #7", Selection).ThreadId;
                next = writer.CreateThread("p", "Fixture", "Other repository", Selection).ThreadId;
                outside = writer.CreateThread("q", "Separate", "Separate Project", Selection).ThreadId;
                ordinary = writer.CreateThread("p", "Fixture", "Ordinary issue", Selection).ThreadId;
                Assert.True(writer.SetLocalPullRequestLink("p", first, Exact, true));
                Assert.True(writer.SetLocalPullRequestLink("p", next, SameNumberOtherRepo, true));
                Assert.True(writer.SetLocalPullRequestLink("q", outside, SameNumberOtherRepo, true));
                Assert.True(writer.SetLocalIssueThreadLink(ordinary, "github", "github.com", "example/repo", "7", true));
            }

            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var displayed = new[] { first, next, outside, ordinary };
            Assert.Equal(new[]
            {
                new LocalPullRequestPaletteLink(first, "p", "example/repo", 7),
                new LocalPullRequestPaletteLink(next, "p", "other/repo", 7),
            }, reader.ReadLocalPullRequestPaletteLinks("#7", "p", displayed).OrderBy(link => link.Repository).ToArray());
            Assert.Equal(new LocalPullRequestPaletteLink(first, "p", "example/repo", 7),
                Assert.Single(reader.ReadLocalPullRequestPaletteLinks(Exact, null, displayed)));
            Assert.Equal(new LocalPullRequestPaletteLink(outside, "q", "other/repo", 7),
                Assert.Single(reader.ReadLocalPullRequestPaletteLinks(SameNumberOtherRepo, "p", [outside])));
            Assert.Empty(reader.ReadLocalPullRequestPaletteLinks(Exact, "p", [next, outside, ordinary]));
            Assert.Empty(reader.ReadLocalPullRequestPaletteLinks("#7", null, displayed));
            Assert.Equal(new[]
            {
                new LocalPullRequestPaletteLink(first, "p", "example/repo", 7),
                new LocalPullRequestPaletteLink(next, "p", "other/repo", 7),
            }, reader.ReadLocalPullRequestPaletteLinks(null, "p", displayed).OrderBy(link => link.Repository).ToArray());
            Assert.Empty(reader.ReadLocalPullRequestPaletteLinks(null, null, displayed));
            Assert.Empty(reader.ReadLocalPullRequestPaletteLinks("#07", "p", displayed));
            Assert.Empty(reader.ReadLocalPullRequestPaletteLinks(Exact + "?x=1", "p", displayed));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ReadRequiresABoundedDisplayedAllowlistAndExcludesUnavailableOwners()
    {
        var root = Directory.CreateTempSubdirectory("lc-pr-palette-scope-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.sqlite"));
            var parent = store.CreateThread("p", "Fixture", "Parent", Selection);
            var side = store.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Child", Selection,
                parent.RuntimeMode, parent.InteractionMode)!;
            var archived = store.CreateThread("p", "Fixture", "Archived", Selection);
            var remote = store.CreateThread("q", "Other", "Unavailable local owner", Selection);
            Assert.True(store.SetLocalPullRequestLink("p", parent.ThreadId, Exact, true));
            Assert.True(store.SetLocalPullRequestLink("p", archived.ThreadId, Exact, true));
            Assert.True(store.SetLocalPullRequestLink("q", remote.ThreadId, Exact, true));
            Assert.False(store.SetLocalPullRequestLink("p", side.ThreadId, Exact, true));
            store.WriteThreadUiStates([KeyValuePair.Create(archived.ThreadId,
                new ThreadUiState(false, false, true, null, false, null, null, null))]);
            store.WriteSetting(ProjectConfiguration.SettingKey("q"), new ProjectConfiguration { RemoteHost = "fixture-remote" }.Serialize());

            Assert.Equal(parent.ThreadId, Assert.Single(store.ReadLocalPullRequestPaletteLinks(Exact, null,
                [parent.ThreadId, side.ThreadId, archived.ThreadId, remote.ThreadId])).ThreadId);
            Assert.Empty(store.ReadLocalPullRequestPaletteLinks(Exact, null, [side.ThreadId, archived.ThreadId, remote.ThreadId]));
            Assert.Empty(store.ReadLocalPullRequestPaletteLinks(Exact, null, []));
            var boundary = Enumerable.Repeat("nonexistent", 99).Append(parent.ThreadId).ToArray();
            Assert.Equal(parent.ThreadId, Assert.Single(store.ReadLocalPullRequestPaletteLinks(Exact, null, boundary)).ThreadId);
            Assert.Empty(store.ReadLocalPullRequestPaletteLinks(Exact, null, [.. boundary, "overflow"]));
            Assert.Empty(store.ReadLocalPullRequestPaletteLinks(Exact, null, [parent.ThreadId, ""]));
            Assert.Empty(store.ReadLocalPullRequestPaletteLinks(Exact, null, [parent.ThreadId, new string('x', 201)]));
        }
        finally { root.Delete(recursive: true); }
    }
}
