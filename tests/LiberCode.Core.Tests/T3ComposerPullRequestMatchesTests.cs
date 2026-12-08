using System.Globalization;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Xunit;
using static LiberCode.Core.Orchestration.ComposerPullRequestMatches;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerPullRequestMatchesTests
{
    private static readonly Repository Owner = Repository.FromVerifiedRoute("github.com/owner/repo")!;
    private static readonly Repository Other = Repository.FromVerifiedRoute("github.com/owner/repo-b")!;
    private static readonly Repository OtherHost = Repository.FromVerifiedRoute("example.invalid/owner/repo")!;

    [Fact] // Frozen packages/shared/src/composerPullRequestMatches.test.ts:23.
    public void ExactNumberBeatsNewerSubstringAndPreservesRecencyAmongTheRest()
    {
        var rows = new[] { Row(Owner, 1234, 3), Row(Owner, 123, 1), Row(Owner, 1230, 2) };
        Assert.Equal([123, 1234, 1230], Rank(Owner, rows, [], "123", limit: 10).Select(row => row.Key.Number));
        Assert.Equal([123], Rank(Owner, rows, [], "000123").Select(row => row.Key.Number));
        Assert.Equal([1234], Rank(Owner, [Row(Owner, 1234, 3)], [], "234").Select(row => row.Key.Number));
    }

    [Fact] // Native authorized-scope adaptation of T3 :61, not its cross-repository result.
    public void DoesNotPromoteForeignRepoOrHostJustBecauseNumberMatches()
    {
        var permitted = Row(Owner, 4, 3);
        var foreignRepo = Row(Other, 4, 4);
        var foreignHost = Row(OtherHost, 4, 4);
        Assert.Same(permitted, Assert.Single(Rank(Owner,
            [foreignRepo, foreignHost, permitted], [foreignRepo, foreignHost], "4")));
        Assert.Null(FromRepositorySnapshot(Owner, Model(OtherHost, 4, 1, "")));
        Assert.Null(FromRepositorySnapshot(Owner, Model(Other, 4, 1, "")));
        Assert.Null(FromRepositorySnapshot(Owner, Model(Owner, 4, 1, "") with { Url = "https://user@github.com/owner/repo/pull/4" }));
    }

    [Fact] // Same-repository retained selections mapped to T3 :77; no unauthorized GitLab row.
    public void PrioritizesLocalLinkedMatchesBeforeAndAfterARefreshedSnapshot()
    {
        var linked7 = Row(Owner, 7, 1, "Fix login");
        var linked8 = Row(Owner, 8, 2, "Fix routing");
        var unrelated = Row(Owner, 10, 3, "Do something else");
        var refreshed8 = Row(Owner, 8, 3, "Fix routing finally");
        var unrelatedRepo = Row(Other, 8, 4, "Fix CI");
        var result9 = Row(Owner, 9, 5, "Fix something");
        Candidate[] links = [linked7, linked8, unrelated, unrelatedRepo];
        Assert.Equal([linked7, linked8], Rank(Owner, [], links, "fix"));
        Assert.Equal([linked7, refreshed8, result9], Rank(Owner, [result9, refreshed8], links, "fix"));
    }

    [Theory]
    [InlineData("github.com", "github.com/owner/repo")]
    [InlineData("enterprise.invalid", null)]
    public async Task InspectorOnlyReportsRepositoryProofFromItsOwnAlreadyScopedRead(string host, string? repository)
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            calls.Add(executable + ":" + args[0]);
            if (executable == "git")
                return args[0] == "remote"
                    ? Task.FromResult((0, $"origin git@{host}:owner/repo.git (fetch)", ""))
                    : Task.FromResult((1, "", ""));
            Assert.Equal("gh", executable);
            Assert.Equal(new[] { "pr", "list", "--state", "all" }, args.Take(4));
            if (repository is null) Assert.DoesNotContain("--repo", args);
            else Assert.Equal(new[] { "--repo", repository }, args.TakeLast(2));
            return Task.FromResult((0, """[{"number":4,"title":"Offline PR","url":"https://github.com/owner/repo/pull/4"}]""", ""));
        }));
        var (items, error, verified) = await service.GetRecentPullRequestSnapshotAsync("fixture");
        Assert.Null(error);
        Assert.Equal(repository, verified);
        Assert.Equal(4, Assert.Single(items).Number);
        Assert.Equal(["git:remote", "git:config", "gh:pr"], calls);
    }

    private static Candidate Row(Repository repository, int number, int date, string title = "") =>
        FromRepositorySnapshot(repository, Model(repository, number, date, title))!;

    private static PullRequestDetail Model(Repository repository, int number, int date, string title) =>
        new(number, title, "OPEN", $"https://{repository.Host}/{repository.Path}/pull/{number}", repository.Path,
            "feature", "main", "fixture", 0, 0, 0, "", DateTimeOffset.Parse($"2026-01-{date:00}", CultureInfo.InvariantCulture));
}
