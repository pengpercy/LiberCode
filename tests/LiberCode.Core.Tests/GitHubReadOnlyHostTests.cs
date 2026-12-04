using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitHubReadOnlyHostTests
{
    [Fact]
    public async Task KnownUnsupportedFetchHostsDoNotCallGhEvenWithAGitHubPushUrl()
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            calls.Add(executable);
            Assert.Equal("git", executable);
            Assert.Equal(new[] { "remote", "-v" }, args);
            return Task.FromResult((0, """
                origin  git@altssh.gitlab.com:team/group/repo.git (fetch) [blob:none]
                origin  git@github.com:team/repo.git (push)
                archive https://user:fixture-secret@bitbucket.org/team/repo (fetch)
                sync    ssh://git@ssh.dev.azure.com/v3/org/team/repo (fetch)
                """.ReplaceLineEndings("\r\n"), ""));
        }));

        var (pullRequests, pullRequestError) = await service.GetOpenPullRequestsAsync("fixture");
        var (issues, issueError) = await service.GetOpenIssuesAsync("fixture");
        Assert.Empty(pullRequests);
        Assert.Empty(issues);
        var error = Assert.IsType<string>(pullRequestError);
        Assert.Equal(error, issueError);
        Assert.Contains("暂不支持", error);
        Assert.Contains("GitLab", error);
        Assert.Contains("Bitbucket", error);
        Assert.Contains("Azure DevOps", error);
        Assert.DoesNotContain("fixture-secret", error);
        Assert.Equal(new[] { "git", "git" }, calls);
    }

    [Theory]
    [InlineData("upstream ssh://git@ssh.github.com:443/team/repo.git (fetch)", "github.com/team/repo")]
    [InlineData("upstream git@enterprise.example:team/repo.git (fetch)", null)]
    [InlineData("upstream https://gitlab.com.example/team/repo.git (fetch)", null)]
    public async Task SingleUsableFetchKeepsValidEmptyListsAndEnterpriseHandling(string fetch, string? expectedRepo)
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, environment, _) =>
        {
            calls.Add(executable == "git" ? args[0] : executable);
            if (executable == "git")
                return args[0] == "remote"
                    ? Task.FromResult((0, "origin git@gitlab.com:team/repo.git (fetch)\n" + fetch, ""))
                    : Task.FromResult((1, "", ""));
            Assert.Equal("gh", executable);
            Assert.Equal(new[] { "pr", "list" }, args.Take(2));
            Assert.Equal("1", environment!["GH_PROMPT_DISABLED"]);
            if (expectedRepo is null) Assert.DoesNotContain("--repo", args);
            else Assert.Equal(new[] { "--repo", expectedRepo }, args.TakeLast(2));
            return Task.FromResult((0, "[]", ""));
        }));

        var (pullRequests, error) = await service.GetOpenPullRequestsAsync("fixture");
        Assert.Empty(pullRequests);
        Assert.Null(error);
        Assert.Equal(new[] { "remote", "config", "gh" }, calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("origin https://github.com/team/repo (push)")]
    [InlineData("origin /home/example/repository with space (fetch)")]
    public async Task MissingHostedFetchHasItsOwnStatusWithoutCallingGh(string remotes)
    {
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            Assert.Equal("git", executable);
            Assert.Equal(new[] { "remote", "-v" }, args);
            return Task.FromResult((0, remotes, ""));
        }));

        var (issues, error) = await service.GetOpenIssuesAsync("fixture");
        Assert.Empty(issues);
        Assert.Contains("未配置", error);
    }

    [Theory]
    [InlineData("mirror", null)]
    [InlineData("origin", "remote.origin.gh-resolved base\nremote.backup.gh-resolved base")]
    public async Task AmbiguousFetchRepositoriesOrConflictingDefaultsNeverCallGh(string remote, string? config)
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            Assert.Equal("git", executable);
            calls.Add(args[0]);
            return args[0] == "remote"
                ? Task.FromResult((0, $"{remote} https://github.com/team/one.git (fetch)\n" +
                    "backup git@github.com:team/two.git (fetch)\nupstream git@github.com:team/three.git (push)", ""))
                : Task.FromResult((config is null ? 1 : 0, config ?? "", ""));
        }));

        var (pullRequests, pullRequestError) = await service.GetOpenPullRequestsAsync("fixture");
        var (issues, issueError) = await service.GetOpenIssuesAsync("fixture");
        Assert.Empty(pullRequests);
        Assert.Empty(issues);
        Assert.Contains("无法唯一确认", pullRequestError);
        Assert.Equal(pullRequestError, issueError);
        Assert.Equal(new[] { "remote", "config", "remote", "config" }, calls);
    }

    [Theory]
    [InlineData("", "github.com/team/original")]
    [InlineData("remote.mirror.gh-resolved base", "github.com/team/fork")]
    [InlineData("remote.mirror.gh-resolved other/selected", "github.com/other/selected")]
    public async Task UniqueOriginOrExplicitDefaultPinsBothReadOnlyCommands(string config, string expectedRepository)
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            if (executable == "git")
            {
                calls.Add(args[0]);
                if (args[0] == "remote")
                    return Task.FromResult((0, "origin https://github.com/team/original.git (fetch)\n" +
                        "mirror git@github.com:team/fork.git (fetch)", ""));
                Assert.Equal(new[] { "config", "--get-regexp", @"^remote\..*\.gh-resolved$" }, args);
                return Task.FromResult((config.Length == 0 ? 1 : 0, config, ""));
            }

            Assert.Equal("gh", executable);
            calls.Add(args[0]);
            Assert.Equal("list", args[1]);
            Assert.Equal(new[] { "--repo", expectedRepository }, args.TakeLast(2));
            return Task.FromResult((0, "[]", ""));
        }));

        Assert.Null((await service.GetOpenPullRequestsAsync("fixture")).Error);
        Assert.Null((await service.GetOpenIssuesAsync("fixture")).Error);
        Assert.Equal(new[] { "remote", "config", "pr", "remote", "config", "issue" }, calls);
    }

    [Theory]
    [InlineData("github.com", true)]
    [InlineData("enterprise.example", false)]
    public async Task ExplicitFetchSelectionPinsBothListingsDespiteDifferentPushDestination(string fetchHost, bool secondFetch)
    {
        var calls = new List<string>();
        const string directory = "offline-fixture";
        var expectedRepository = $"{fetchHost}/review/selected";
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (cwd, executable, args, _, environment, _) =>
        {
            Assert.Equal(directory, cwd);
            if (executable == "git")
            {
                calls.Add(args[0]);
                if (args[0] == "remote")
                {
                    Assert.Equal(new[] { "remote", "-v" }, args);
                    var listing = $"mirror git@{fetchHost}:review/selected.git (fetch)\n" +
                        "mirror git@github.com:push-owner/publish-only.git (push)\n";
                    if (secondFetch)
                        listing += "upstream https://github.com/decoy/preferred-by-name.git (fetch)\n" +
                            "upstream git@github.com:decoy/write.git (push)\n";
                    return Task.FromResult((0, listing, ""));
                }

                Assert.Equal(new[] { "config", "--get-regexp", @"^remote\..*\.gh-resolved$" }, args);
                return Task.FromResult((0, "remote.mirror.gh-resolved base\n", ""));
            }

            Assert.Equal("gh", executable);
            calls.Add(args[0]);
            Assert.Contains(args[0], new[] { "pr", "issue" });
            Assert.Equal("list", args[1]);
            Assert.Equal("1", environment!["GH_PROMPT_DISABLED"]);
            Assert.Equal(new[] { "--repo", expectedRepository }, args.TakeLast(2));
            Assert.DoesNotContain(args, arg => arg.Contains("push-owner", StringComparison.Ordinal));
            return Task.FromResult((0, args[0] == "pr"
                ? """[{"number":17,"title":"Fixture PR","state":"OPEN","url":"https://example.test/pr/17","headRefName":"fixture"}]"""
                : """[{"number":21,"title":"Fixture issue","state":"OPEN","url":"https://example.test/issue/21"}]""", ""));
        }));

        var (pullRequests, prError) = await service.GetOpenPullRequestsAsync(directory);
        var (issues, issueError) = await service.GetOpenIssuesAsync(directory);
        Assert.Null(prError);
        Assert.Null(issueError);
        Assert.Equal(17, Assert.Single(pullRequests).Number);
        Assert.Equal(21, Assert.Single(issues).Number);
        Assert.Equal(new[] { "remote", "config", "pr", "remote", "config", "issue" }, calls);
    }

    [Theory]
    [InlineData("enterprise.example", "", null)]
    [InlineData("enterprise.example", "remote.origin.gh-resolved base", "enterprise.example/team/original")]
    [InlineData("enterprise-alias", "remote.origin.gh-resolved base", null)]
    public async Task DistinctEnterpriseRepositoriesRequireAnExplicitQualifiedDefault(
        string host, string config, string? expectedRepository)
    {
        var calledGh = false;
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            if (executable == "git")
                return args[0] == "remote"
                    ? Task.FromResult((0, $"origin git@{host}:team/original.git (fetch)\n" +
                        $"mirror git@{host}:team/fork.git (fetch)", ""))
                    : Task.FromResult((config.Length == 0 ? 1 : 0, config, ""));

            calledGh = true;
            Assert.Equal("gh", executable);
            Assert.NotNull(expectedRepository);
            Assert.Equal(new[] { "--repo", expectedRepository }, args.TakeLast(2));
            return Task.FromResult((0, "[]", ""));
        }));

        var (issues, error) = await service.GetOpenIssuesAsync("fixture");
        Assert.Empty(issues);
        Assert.Equal(expectedRepository is not null, calledGh);
        if (expectedRepository is null) Assert.Contains("无法唯一确认", error);
        else Assert.Null(error);
    }

    [Theory]
    [InlineData("team/project", "main", "team/project", "main", true, 1)]
    [InlineData("team/project", "main", "team/project", "release", false, 1)]
    [InlineData("team/project", "main", "renamed/project", "main", false, 1)]
    [InlineData("team/project", "main", "team/project", null, false, 1)]
    [InlineData("renamed/project", "main", "team/project", "main", false, 0)]
    public async Task MergedHeadRequiresTheSameHostedDefaultBranchAfterReadOnlyLookup(
        string initiallyReturnedRepo, string initialDefault, string latestRepo, string? latestDefault, bool expected, int expectedPrReads)
    {
        const string checkout = "synthetic-checkout";
        const string repository = "github.com/team/project";
        const string branch = "feature";
        var commit = new string('a', 40);
        var metadataReads = 0;
        var prReads = 0;
        var service = new GitHubSourceControlService(new ProjectMachine("fake-only", (directory, executable, args, _, _, _) =>
        {
            Assert.Equal(checkout, directory);
            if (executable == "git")
            {
                if (args.SequenceEqual(["remote"]))
                    return Task.FromResult((0, "origin\n", ""));
                if (args.SequenceEqual(["remote", "get-url", "--", "origin"]) ||
                    args.SequenceEqual(["remote", "get-url", "--push", "--", "origin"]))
                    return Task.FromResult((0, $"https://{repository}.git\n", ""));
                Assert.Equal("config", args[0]);
                Assert.Equal("--get-regexp", args[1]);
                return Task.FromResult((1, "", ""));
            }

            Assert.Equal("gh", executable);
            if (args[0] == "repo")
            {
                Assert.Equal(new[] { "repo", "view", repository, "--json", "nameWithOwner,defaultBranchRef,parent" }, args);
                var first = ++metadataReads == 1;
                var repo = first ? initiallyReturnedRepo : latestRepo;
                var defaultBranch = first ? initialDefault : latestDefault;
                return Task.FromResult((0, System.Text.Json.JsonSerializer.Serialize(new
                {
                    nameWithOwner = repo,
                    defaultBranchRef = defaultBranch is null ? null : new { name = defaultBranch }
                }), ""));
            }

            Assert.Equal(new[] { "pr", "list", "--repo", repository, "--state", "merged", "--head", branch, "--base",
                initialDefault, "--limit", "100", "--json", "state,headRefName,headRefOid,baseRefName,headRepository,headRepositoryOwner" }, args);
            prReads++;
            return Task.FromResult((0, System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new { state = "MERGED", headRefName = branch, headRefOid = commit, baseRefName = initialDefault,
                    headRepository = new { nameWithOwner = "team/project" } }
            }), ""));
        }));

        Assert.Equal(expected, await service.HasMergedHeadAsync(checkout, branch, commit, default));
        Assert.Equal(expectedPrReads, prReads);
        Assert.Equal(expectedPrReads == 0 ? 1 : 2, metadataReads);
    }

    [Theory]
    [InlineData(4, "", "GitHub CLI 未登录，或当前凭据已失效。请在运行 gh 的设备检查登录状态。")]
    [InlineData(1, "To get started with GitHub CLI, please run:  gh auth login", "GitHub CLI 未登录，或当前凭据已失效。请在运行 gh 的设备检查登录状态。")]
    [InlineData(1, "HTTP 401: Bad credentials", "GitHub CLI 未登录，或当前凭据已失效。请在运行 gh 的设备检查登录状态。")]
    [InlineData(1, "GraphQL: Bad credentials (repository)", "GitHub CLI 未登录，或当前凭据已失效。请在运行 gh 的设备检查登录状态。")]
    [InlineData(2, "Cancelled by user", "GitHub CLI 请求已取消。")]
    [InlineData(1, "HTTP 403: API rate limit exceeded", "无法读取 GitHub 仓库数据。请检查仓库访问权限和网络连接。")]
    [InlineData(1, "GraphQL: Could not resolve to a Repository", "无法读取 GitHub 仓库数据。请检查仓库访问权限和网络连接。")]
    public async Task CliStatusDoesNotLeakOutputOrInvokeAuthentication(
        int exitCode, string signal, string expectedMessage)
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, environment, _) =>
        {
            calls.Add(executable + ":" + args[0]);
            if (executable == "git")
                return args[0] == "remote"
                    ? Task.FromResult((0, "origin git@github.com:fixture/review.git (fetch)\n" +
                        "origin git@github.com:fixture/writes-only.git (push)", ""))
                    : Task.FromResult((1, "", ""));

            Assert.Equal("gh", executable);
            Assert.Contains(args[0], new[] { "pr", "issue" });
            Assert.Equal("list", args[1]);
            Assert.Equal("1", environment!["GH_PROMPT_DISABLED"]);
            Assert.Equal(new[] { "--repo", "github.com/fixture/review" }, args.TakeLast(2));
            return Task.FromResult((exitCode, "fixture-sensitive-stdout",
                signal + "\r\nrequest details: https://user:fixture-secret@github.com/fixture/review"));
        }));

        var (pullRequests, prError) = await service.GetOpenPullRequestsAsync("fixture");
        var (issues, issueError) = await service.GetOpenIssuesAsync("fixture");
        Assert.Empty(pullRequests);
        Assert.Empty(issues);
        Assert.Equal(expectedMessage, prError);
        Assert.Equal(expectedMessage, issueError);
        Assert.DoesNotContain("fixture-secret", prError);
        Assert.DoesNotContain("fixture-sensitive-stdout", issueError);
        Assert.Equal(new[] { "git:remote", "git:config", "gh:pr", "git:remote", "git:config", "gh:issue" }, calls);
    }

    [Fact]
    public async Task EquivalentPublicFetchUrlsDoNotManufactureAmbiguity()
    {
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            if (executable == "git")
                return args[0] == "remote"
                    ? Task.FromResult((0, "mirror https://github.com/team/name.git (fetch)\n" +
                        "copy ssh://git@ssh.github.com:443/TEAM/NAME.git (fetch)", ""))
                    : Task.FromResult((1, "", ""));

            Assert.Equal("gh", executable);
            Assert.Equal(new[] { "--repo", "github.com/team/name" }, args.TakeLast(2));
            return Task.FromResult((0, "[]", ""));
        }));

        Assert.Null((await service.GetOpenIssuesAsync("fixture")).Error);
    }
}
