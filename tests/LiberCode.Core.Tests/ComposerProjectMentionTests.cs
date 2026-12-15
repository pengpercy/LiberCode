using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerProjectMentionTests
{
    private const string EnvironmentId = "env-composer";
    private static readonly ComposerProjectCandidate Common =
        new("common", EnvironmentId, "Common library", "/work/Shared code");

    // Frozen packages/client-runtime/src/composerThreadItems.test.ts:14–42.
    [Fact]
    public void ReferencesProjectsByHostFolderWithoutRemoteArchivedOrScratchRows()
    {
        ComposerProjectCandidate[] projects =
        [
            Common,
            Common with { Id = "remote", EnvironmentId = "other" },
            Common with { Id = "archived", Archived = true },
            Common with { Id = "scratch", Scratch = true }
        ];
        foreach (var query in new[] { " COMMON ", "shared" })
        {
            var (owner, item) = Assert.Single(Match(projects, query));
            Assert.Same(Common, owner);
            Assert.Equal("project:env-composer:common", item.Id);
            Assert.Equal("path", item.Type);
            Assert.Equal("/work/Shared code", item.Path);
            Assert.Equal("Common library", item.Label);
            Assert.Equal("/work/Shared code", item.Description);
            Assert.Equal("[Shared code](/work/Shared%20code)", item.Markdown);
        }
        Assert.Empty(Match(projects, ""));
        Assert.Empty(Match(projects, "missing"));
    }

    [Fact]
    public void IgnoresCommonParentsAndLimitsEligibleRowsInCatalogueOrder()
    {
        var projects = Enumerable.Range(0, 7).Select(n => Common with
        {
            Id = n.ToString(System.Globalization.CultureInfo.InvariantCulture), WorkspaceRoot = $"/work/Shared {n}"
        }).ToArray();
        Assert.Empty(Match(projects, "work"));
        Assert.Empty(Match(projects, "  "));
        Assert.Equal(projects.Take(5), Match(projects, "shared").Select(pair => pair.Owner));
    }

    [Theory]
    [InlineData("//server/share")]
    [InlineData(@"\\server\folder")]
    [InlineData("relative/project")]
    [InlineData("/work/../project")]
    [InlineData("/work/project:12")]
    [InlineData("/work/unsafe\nfolder")]
    public void CannotOfferAmbiguousOrUnsafeDirectoryPaths(string root) =>
        Assert.Empty(Match([Common with { WorkspaceRoot = root }], "common"));

    private static IEnumerable<(ComposerProjectCandidate Owner, ComposerProjectItem Item)> Match(
        ComposerProjectCandidate[] projects, string query) =>
        ThreadSearchQuery.MatchComposerProjects(projects, EnvironmentId, query, project => project);
}
