using System.Diagnostics;
using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitQuickPublicationTests : IDisposable
{
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("libercode-publication-entry-");
    private readonly GitQuickPublication _publication = new();
    private string _checkout = "";
    private string _remote = "";
    private string _before = "";

    [Fact]
    public async Task ConfirmCommitsOnlyStagedBytesAndPushesOnlyTheNamedUpstream()
    {
        await InitializeAsync();
        await StageAsync();
        await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "not staged addition");
        await File.WriteAllTextAsync(Path.Combine(_checkout, "private.txt"), "never publish this");
        await Git(_checkout, "config", "push.default", "matching");
        await Git(_checkout, "config", "remote.target.push", "refs/heads/current:refs/heads/wrong");
        var index = File.ReadAllBytes(Path.Combine(_checkout, ".git", "index"));

        var plan = await ReviewAsync();
        Assert.Equal(_remote, plan.Endpoint);
        Assert.Equal("target", plan.Remote);
        Assert.Equal("refs/heads/review", plan.RemoteBranch);
        Assert.Equal("tracked.txt", Assert.Single(plan.Staged!.StagedFiles).RelativePath);
        Assert.Equal(_before, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(index, File.ReadAllBytes(Path.Combine(_checkout, ".git", "index")));
        Assert.Empty(await Git(_remote, "for-each-ref", "refs/heads/wrong"));

        Assert.Equal(GitQuickPublicationStatus.Pushed, await _publication.ExecuteConfirmedAsync(plan, () => true));
        var commit = await Git(_checkout, "rev-parse", "HEAD");
        Assert.Equal(commit, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.Equal("staged payload", await Git(_remote, "show", $"{commit}:tracked.txt"));
        Assert.Equal("tracked.txt", await Git(_remote, "diff-tree", "--no-commit-id", "--name-only", "-r", commit));
        Assert.Equal("not staged addition", await File.ReadAllTextAsync(Path.Combine(_checkout, "tracked.txt")));
        Assert.Equal("never publish this", await File.ReadAllTextAsync(Path.Combine(_checkout, "private.txt")));
        Assert.Empty(await Git(_remote, "for-each-ref", "refs/heads/wrong"));
        Assert.False(File.Exists(Path.Combine(_checkout, ".git", "index.lock")));
        Assert.Equal(GitQuickPublicationStatus.Stale, await _publication.ExecuteConfirmedAsync(plan, () => true));
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("destination")]
    [InlineData("endpoint")]
    [InlineData("branch")]
    [InlineData("view")]
    public async Task RefusesConfirmationWhoseIdentityHasChanged(string change)
    {
        await InitializeAsync();
        await StageAsync();
        var plan = await ReviewAsync();
        switch (change)
        {
            case "staging":
                await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "changed staging");
                await Git(_checkout, "add", "--", "tracked.txt");
                break;
            case "destination":
                await Git(_checkout, "config", "branch.current.merge", "refs/heads/other");
                break;
            case "endpoint":
                await Git(_checkout, "remote", "set-url", "--push", "target", Path.Combine(_sandbox.FullName, "does-not-exist"));
                break;
            case "branch":
                await Git(_checkout, "checkout", "-b", "other");
                break;
        }
        var status = await _publication.ExecuteConfirmedAsync(plan, () => change != "view");
        Assert.Equal(change == "view" ? GitQuickPublicationStatus.WorkspaceChanged : GitQuickPublicationStatus.Stale, status);
        Assert.Equal(_before, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.False(File.Exists(Path.Combine(_checkout, ".git", "index.lock")));
    }

    [Fact]
    public async Task PushOnlyDoesNotCommitOrAutoStageAndRejectsAmbiguousRemotes()
    {
        await InitializeAsync();
        await StageAsync();
        var read = await _publication.PrepareAsync(_checkout, includeCommit: false);
        var plan = Assert.IsType<GitQuickPublicationPlan>(read.Plan);
        Assert.Null(plan.Staged);
        Assert.Equal(GitQuickPublicationStatus.Pushed, await _publication.ExecuteConfirmedAsync(plan, () => true));
        Assert.Equal(_before, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal("staged payload", await Git(_checkout, "show", ":tracked.txt"));
        await Git(_checkout, "config", "branch.current.pushRemote", "different");
        Assert.Equal(GitQuickPublicationStatus.TargetUnavailable,
            (await _publication.PrepareAsync(_checkout, includeCommit: false)).Status);
        await Git(_checkout, "config", "--unset", "branch.current.pushRemote");
        var second = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "second.git")).FullName;
        await Git(second, "init", "--bare");
        await Git(_checkout, "config", "--add", "remote.target.pushurl", _remote);
        await Git(_checkout, "config", "--add", "remote.target.pushurl", second);
        Assert.Equal(GitQuickPublicationStatus.TargetUnavailable,
            (await _publication.PrepareAsync(_checkout, includeCommit: false)).Status);
    }

    [Fact]
    public async Task PushesToTheConfiguredForkWithoutChangingPullUpstream()
    {
        await InitializeAsync();
        var publication = new GitQuickPublication(new GitPublicationJournal(Path.Combine(_sandbox.FullName, "fork-journal")));
        await Git(_checkout, "branch", "-m", "topic");
        await Git(_checkout, "remote", "rename", "target", "upstream");
        await Git(_checkout, "push", "-u", "upstream", "HEAD:refs/heads/topic");
        var fork = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "fork.git")).FullName;
        await Git(fork, "init", "--bare");
        fork = await Git(fork, "rev-parse", "--absolute-git-dir");
        await Git(_checkout, "remote", "add", "fork", fork);
        await Git(_checkout, "push", "fork", "HEAD:refs/heads/topic", "HEAD:refs/heads/untouched");
        await Git(_checkout, "config", "branch.topic.pushRemote", "fork");
        await File.WriteAllTextAsync(Path.Combine(_checkout, "fork.txt"), "fork update\n");
        await Git(_checkout, "add", "--", "fork.txt");
        await Git(_checkout, "commit", "-qm", "Add fork update");
        var commit = await Git(_checkout, "rev-parse", "HEAD");
        var dirty = Path.Combine(_checkout, "tracked.txt");
        await File.WriteAllTextAsync(dirty, "local working edit not ready to publish");
        var beforeIndex = await File.ReadAllBytesAsync(Path.Combine(_checkout, ".git", "index"));
        var beforeUpstream = await Git(_remote, "show-ref");

        var prepared = await publication.PrepareAsync(_checkout, includeCommit: false);
        Assert.Equal(GitQuickPublicationStatus.Ready, prepared.Status);
        var plan = Assert.IsType<GitQuickPublicationPlan>(prepared.Plan);
        Assert.Equal("fork", plan.Remote);
        Assert.Equal(fork, plan.Endpoint);
        Assert.Equal("refs/heads/topic", plan.RemoteBranch);
        Assert.Equal(commit, plan.CurrentCommit);
        Assert.Equal(_before, await Git(fork, "rev-parse", "refs/heads/topic"));

        await Git(_checkout, "config", "branch.topic.pushRemote", "upstream");
        Assert.Equal(GitQuickPublicationStatus.Stale, await publication.ExecuteConfirmedAsync(plan, () => true));
        Assert.Equal(beforeUpstream, await Git(_remote, "show-ref"));
        Assert.Equal(_before, await Git(fork, "rev-parse", "refs/heads/topic"));

        await Git(_checkout, "config", "branch.topic.pushRemote", "fork");
        var confirmed = Assert.IsType<GitQuickPublicationPlan>((await publication.PrepareAsync(_checkout, includeCommit: false)).Plan);
        Assert.Equal(GitQuickPublicationStatus.Pushed, await publication.ExecuteConfirmedAsync(confirmed, () => true));
        Assert.Equal(commit, await Git(fork, "rev-parse", "refs/heads/topic"));
        Assert.Equal("Add fork update", await Git(fork, "log", "-1", "--format=%s", "refs/heads/topic"));
        Assert.Equal(_before, await Git(fork, "rev-parse", "refs/heads/untouched"));
        Assert.Equal(beforeUpstream, await Git(_remote, "show-ref"));
        Assert.Equal("upstream/topic", await Git(_checkout, "rev-parse", "--abbrev-ref", "@{upstream}"));
        Assert.Equal(commit, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(beforeIndex, await File.ReadAllBytesAsync(Path.Combine(_checkout, ".git", "index")));
        Assert.Equal("local working edit not ready to publish", await File.ReadAllTextAsync(dirty));
        Assert.Equal("initial", await Git(fork, "show", "refs/heads/topic:tracked.txt"));

        var receipt = Assert.IsType<GitQuickPublicationReceipt>(await publication.GetCurrentReceiptAsync(_checkout));
        Assert.Equal("upstream", receipt.PullRemote);
        Assert.Equal("refs/heads/topic", receipt.PullReference);
        Assert.Equal("fork", receipt.ExplicitPushRemote);
        await Git(_checkout, "config", "branch.topic.merge", "refs/heads/review");
        Assert.Null(await publication.GetCurrentReceiptAsync(_checkout));
        Assert.Equal(GitQuickPublicationStatus.Stale, await publication.ResumePushConfirmedAsync(receipt, () => true));
        Assert.Equal(commit, await Git(fork, "rev-parse", "refs/heads/topic"));
        Assert.Equal(beforeUpstream, await Git(_remote, "show-ref"));
    }

    [Fact]
    public async Task PushOnlyPublishesExistingCommitWithoutStagingAnUntrackedDirectory()
    {
        await InitializeAsync();
        const string subject = "Existing commit for push-only review";
        await StageAsync();
        var noHooks = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "no-hooks")).FullName;
        await Git(_checkout, "-c", $"core.hooksPath={noHooks}", "commit", "-m", subject);
        var head = await Git(_checkout, "rev-parse", "HEAD");
        Assert.NotEqual(_before, head);
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));

        var untracked = Directory.CreateDirectory(Path.Combine(_checkout, "private-local", "nested")).FullName;
        var untrackedFile = Path.Combine(untracked, "settings.txt");
        await File.WriteAllTextAsync(untrackedFile, "local only");
        var status = await Git(_checkout, "status", "--porcelain=v1", "--untracked-files=all");
        Assert.Equal("?? private-local/nested/settings.txt", status);

        var review = await _publication.PrepareAsync(_checkout, includeCommit: false);
        var plan = Assert.IsType<GitQuickPublicationPlan>(review.Plan);
        Assert.Null(plan.Staged);
        Assert.Equal(_remote, plan.Endpoint);
        Assert.Equal("refs/heads/review", plan.RemoteBranch);
        Assert.Equal(GitQuickPublicationStatus.Pushed, await _publication.ExecuteConfirmedAsync(plan, () => true));

        Assert.Equal(head, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(head, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.Equal(subject, await Git(_remote, "log", "-1", "--format=%s", "refs/heads/review"));
        Assert.Equal(status, await Git(_checkout, "status", "--porcelain=v1", "--untracked-files=all"));
        Assert.Equal("local only", await File.ReadAllTextAsync(untrackedFile));
        Assert.Empty(await Git(_remote, "ls-tree", "-r", "refs/heads/review", "--", "private-local"));
    }

    [Theory]
    [InlineData(false, "PushRejectedByRemote")]
    [InlineData(true, "PushRejectedNonFastForward")]
    public async Task ReportsAResumedPushRejectionAfterRecheckingTheDestination(bool diverged, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await StageAsync();
        var localHook = Path.Combine(_checkout, ".git", "hooks", "pre-push");
        await ExecutableFixture.WriteAsync(localHook, "#!/bin/sh\nexit 1\n");
        var publication = new GitQuickPublication(new GitPublicationJournal(Path.Combine(_sandbox.FullName, "publications")));
        var plan = Assert.IsType<GitQuickPublicationPlan>((await publication.PrepareAsync(_checkout, true)).Plan);
        Assert.Equal(GitQuickPublicationStatus.CommittedPushUnconfirmed, await publication.ExecuteConfirmedAsync(plan, () => true));
        var receipt = Assert.IsType<GitQuickPublicationReceipt>(await publication.GetCurrentReceiptAsync(_checkout));
        Assert.False(receipt.Pushed);
        File.Delete(localHook);
        var expectedRemote = _before;
        if (diverged)
        {
            var tree = await Git(_checkout, "rev-parse", _before + "^{tree}");
            expectedRemote = await Git(_checkout, "commit-tree", tree, "-p", _before, "-m", "other history");
            await Git(_checkout, "push", "target", expectedRemote + ":refs/heads/review");
        }
        else
        {
            await ExecutableFixture.WriteAsync(Path.Combine(_remote, "hooks", "pre-receive"), "#!/bin/sh\nexit 1\n");
        }
        var result = await publication.ResumePushConfirmedAsync(receipt, () => true);
        Assert.Equal(expectedRemote, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.Equal(receipt.Commit, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(receipt, await publication.GetCurrentReceiptAsync(_checkout));
        Assert.Equal(expected, result.ToString());
    }

    [Theory]
    [InlineData(false, false, "PushRejectedByRemote")]
    [InlineData(true, false, "PushRejectedNonFastForward")]
    [InlineData(false, true, "CommittedPushRejectedByRemote")]
    [InlineData(true, true, "CommittedPushRejectedNonFastForward")]
    public async Task ReportsTheConfirmedDestinationRejectionWithoutMovingTheRemote(
        bool diverged, bool includeCommit, string expected)
    {
        if (!diverged && OperatingSystem.IsWindows()) return; // the local receive hook runs under sh
        await InitializeAsync();
        await StageAsync();
        if (!includeCommit) await Git(_checkout, "commit", "-m", "candidate");
        var expectedRemote = _before;
        if (diverged)
        {
            var tree = await Git(_checkout, "rev-parse", _before + "^{tree}");
            expectedRemote = await Git(_checkout, "commit-tree", tree, "-p", _before, "-m", "competing push");
            await Git(_checkout, "push", "target", expectedRemote + ":refs/heads/review");
        }
        else
        {
            await ExecutableFixture.WriteAsync(Path.Combine(_remote, "hooks", "pre-receive"),
                "#!/bin/sh\nprintf 'server-only details\\n' >&2\nexit 1\n");
        }
        var start = await Git(_checkout, "rev-parse", "HEAD");
        var approved = Assert.IsType<GitQuickPublicationPlan>(
            (await _publication.PrepareAsync(_checkout, includeCommit)).Plan);
        var status = await _publication.ExecuteConfirmedAsync(approved, () => true);
        Assert.Equal(expectedRemote, await Git(_remote, "rev-parse", "refs/heads/review"));
        var local = await Git(_checkout, "rev-parse", "HEAD");
        if (includeCommit)
        {
            Assert.NotEqual(start, local);
            Assert.Equal(start, await Git(_checkout, "rev-parse", local + "^"));
        }
        else Assert.Equal(start, local);
        Assert.Equal(GitQuickPublicationStatus.Stale, await _publication.ExecuteConfirmedAsync(approved, () => true));
        Assert.Equal(expected, status.ToString());
    }

    [Theory]
    [InlineData("pre-commit", "exit 1", GitQuickPublicationStatus.CommitFailed)]
    [InlineData("post-commit", "git config branch.current.merge refs/heads/changed", GitQuickPublicationStatus.CommittedWithoutPush)]
    [InlineData("pre-push", "exit 1", GitQuickPublicationStatus.CommittedPushUnconfirmed)]
    [InlineData("commit-msg", "printf 'changed message\n' > \"$1\"", GitQuickPublicationStatus.CommittedWithoutPush)]
    public async Task HooksKeepTheirBehaviorAndNoFailedStepIsReportedAsPushed(string hook, string command,
        GitQuickPublicationStatus expected)
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await StageAsync();
        await ExecutableFixture.WriteAsync(Path.Combine(_checkout, ".git", "hooks", hook),
            $"#!/bin/sh\n{command}\n");
        var plan = await ReviewAsync();
        Assert.Equal(expected, await _publication.ExecuteConfirmedAsync(plan, () => true));
        Assert.Equal(expected == GitQuickPublicationStatus.CommitFailed, _before == await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedPushReopensTheReceiptAndNeverRecommits(bool alreadyLanded)
    {
        if (OperatingSystem.IsWindows()) return;
        await InitializeAsync();
        await StageAsync();
        var hook = Path.Combine(_checkout, ".git", "hooks", "pre-push");
        await ExecutableFixture.WriteAsync(hook, "#!/bin/sh\nexit 1\n");
        var journal = new GitPublicationJournal(Path.Combine(_sandbox.FullName, "publications"));
        var original = new GitQuickPublication(journal);
        var plan = Assert.IsType<GitQuickPublicationPlan>((await original.PrepareAsync(_checkout, true)).Plan);
        Assert.Equal(GitQuickPublicationStatus.CommittedPushUnconfirmed, await original.ExecuteConfirmedAsync(plan, () => true));

        var reopened = new GitQuickPublication(new GitPublicationJournal(Path.Combine(_sandbox.FullName, "publications")));
        var reviewed = Assert.IsType<GitQuickPublicationReceipt>(await reopened.GetCurrentReceiptAsync(_checkout));
        Assert.False(reviewed.Pushed);
        Assert.Equal(await Git(_checkout, "rev-parse", "HEAD"), reviewed.Commit);
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));
        var pushOnly = Assert.IsType<GitQuickPublicationPlan>((await reopened.PrepareAsync(_checkout, false)).Plan);
        Assert.Equal(GitQuickPublicationStatus.PushUnconfirmed, await reopened.ExecuteConfirmedAsync(pushOnly, () => true));
        Assert.Equal(GitQuickPublicationStatus.Stale, await reopened.ResumePushConfirmedAsync(reviewed, () => false));
        Assert.Equal(_before, await Git(_remote, "rev-parse", "refs/heads/review"));
        File.Delete(hook);
        if (alreadyLanded)
        {
            await Git(_checkout, "push", "target", "HEAD:refs/heads/review");
            await ExecutableFixture.WriteAsync(hook, "#!/bin/sh\nexit 1\n");
        }
        Assert.Equal(alreadyLanded ? GitQuickPublicationStatus.AlreadyPushed : GitQuickPublicationStatus.Pushed,
            await reopened.ResumePushConfirmedAsync(reviewed, () => true));
        Assert.True((await original.GetCurrentReceiptAsync(_checkout))!.Pushed);
        Assert.Equal(reviewed.Commit, await Git(_remote, "rev-parse", "refs/heads/review"));
        Assert.Equal(reviewed.Commit, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal("2", await Git(_checkout, "rev-list", "--count", "HEAD"));

    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmedPublicationRechecksTheDestinationBeforeSkipping(bool removed)
    {
        await InitializeAsync();
        await StageAsync();
        var publication = new GitQuickPublication(new GitPublicationJournal(Path.Combine(_sandbox.FullName, "publications")));
        var first = Assert.IsType<GitQuickPublicationPlan>((await publication.PrepareAsync(_checkout, true)).Plan);
        Assert.Equal(GitQuickPublicationStatus.Pushed, await publication.ExecuteConfirmedAsync(first, () => true));
        var receipt = Assert.IsType<GitQuickPublicationReceipt>(await publication.GetCurrentReceiptAsync(_checkout));
        Assert.True(receipt.Pushed);
        Assert.Equal(GitQuickPublicationStatus.AlreadyPushed, await publication.ResumePushConfirmedAsync(receipt, () => true));

        if (removed) await Git(_remote, "update-ref", "-d", "refs/heads/review");
        else await Git(_remote, "update-ref", "refs/heads/review", _before);
        var expected = removed ? "ConfirmedDestinationMissing" : "ConfirmedDestinationChanged";
        var repeat = Assert.IsType<GitQuickPublicationPlan>((await publication.PrepareAsync(_checkout, false)).Plan);
        var result = await publication.ExecuteConfirmedAsync(repeat, () => true);
        var resume = await publication.ResumePushConfirmedAsync(receipt, () => true);
        Assert.Equal(expected, result.ToString());
        Assert.Equal(expected, resume.ToString());
        Assert.Equal(removed ? "" : _before, await Git(_remote, "for-each-ref", "--format=%(objectname)", "refs/heads/review"));
        Assert.Equal(receipt.Commit, await Git(_checkout, "rev-parse", "HEAD"));
        Assert.Equal(receipt, await publication.GetCurrentReceiptAsync(_checkout));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("already-exists")]
    [InlineData("uncertain")]
    [InlineData("repo-drift")]
    [InlineData("foreign-head")]
    public async Task PullRequestsUseExactGitHubTargetAndNeverDuplicateACreate(string scenario)
    {
        await InitializeAsync();
        var identity = (await new GitRollbackPreflight().CaptureExpectationAsync(_checkout, _before))!;
        const string endpoint = "https://github.com/fixture-owner/fixture-repo.git";
        const string repository = "fixture-owner/fixture-repo";
        const string link = "https://github.com/fixture-owner/fixture-repo/pull/25";
        await Git(_checkout, "remote", "set-url", "--push", "target", endpoint);
        var journal = new GitPublicationJournal(Path.Combine(_sandbox.FullName, "publications"));
        using (var file = journal.TryLock(identity)!)
            file.Write(new(_checkout, "refs/heads/current", _before, "target", endpoint, "refs/heads/review", true));

        var writes = 0;
        var opened = scenario == "already-exists";
        var repositoryId = 17;
        var paths = new List<string>();
        var api = new GitHubPublication((start, _) =>
        {
            var args = start.ArgumentList;
            Assert.Equal("gh", start.FileName);
            Assert.Equal(_checkout, start.WorkingDirectory);
            Assert.Equal(new[] { "api", "--hostname", "github.com", "--method" }, args.Take(4));
            Assert.Equal("1", start.Environment["GH_PROMPT_DISABLED"]);
            Assert.False(start.Environment.ContainsKey("GH_REPO"));
            var path = args[5];
            paths.Add(path);
            Assert.StartsWith($"repos/{repository}", path);
            var repo = new { id = repositoryId, full_name = repository, default_branch = "main",
                archived = false, disabled = false, permissions = new { push = true } };
            var head = new { @ref = "review", sha = _before, repo };
            var target = new { @ref = "main", repo };
            var pr = new { @base = target, head, state = "open", number = 25, html_url = link };
            if (path == $"repos/{repository}")
                return Task.FromResult((0, System.Text.Json.JsonSerializer.Serialize(repo), ""));
            if (path == $"repos/{repository}/git/ref/heads/review")
                return Task.FromResult((0, System.Text.Json.JsonSerializer.Serialize(new
                {
                    @ref = "refs/heads/review", @object = new { sha = scenario == "foreign-head" ? new string('f', 40) : _before }
                }), ""));
            if (path.StartsWith($"repos/{repository}/pulls?state=open", StringComparison.Ordinal))
            {
                Assert.Contains("head=fixture-owner%3Areview", path);
                Assert.Contains("base=main", path);
                return Task.FromResult((0, opened ? System.Text.Json.JsonSerializer.Serialize(new[] { pr }) : "[]", ""));
            }
            Assert.Equal("POST", args[4]);
            Assert.Equal($"repos/{repository}/pulls", path);
            Assert.Contains("head=review", args);
            Assert.Contains("base=main", args);
            Assert.Contains("title=fixture", args);
            Assert.Contains("body=", args);
            writes++;
            if (scenario == "uncertain") return Task.FromResult((1, "", "sensitive transport output must not be shown"));
            opened = true;
            return Task.FromResult((0, System.Text.Json.JsonSerializer.Serialize(pr), ""));
        });
        var service = new GitQuickPublication(journal, api);
        var initial = await service.PreparePullRequestAsync(_checkout);
        Assert.Equal(0, writes);
        if (scenario == "foreign-head")
        {
            Assert.Equal(GitPullRequestPublicationStatus.Stale, initial.Status);
            return;
        }
        if (opened)
        {
            Assert.Equal(GitPullRequestPublicationStatus.Existing, initial.Status);
            Assert.Equal(link, initial.Url);
            return;
        }
        var review = Assert.IsType<GitPullRequestReview>(initial.Review);
        if (scenario == "repo-drift") repositoryId++;
        var result = await service.CreatePullRequestConfirmedAsync(review, () => true);
        if (scenario == "repo-drift")
        {
            Assert.Equal(GitPullRequestPublicationStatus.Stale, result.Status);
            Assert.Equal(0, writes);
            return;
        }
        Assert.Equal(scenario == "create" ? GitPullRequestPublicationStatus.Created : GitPullRequestPublicationStatus.AwaitingConfirmation, result.Status);
        Assert.Equal(1, writes);
        var reopened = new GitQuickPublication(new GitPublicationJournal(Path.Combine(_sandbox.FullName, "publications")), api);
        if (scenario == "uncertain")
        {
            Assert.Equal(GitPullRequestPublicationStatus.AwaitingConfirmation, (await reopened.PreparePullRequestAsync(_checkout)).Status);
            opened = true; // The first request reached GitHub despite an ambiguous client result.
        }
        var next = await reopened.PreparePullRequestAsync(_checkout);
        Assert.Equal(link, next.Url);
        Assert.Single(paths, line => line == $"repos/{repository}/pulls");
    }

    private async Task<GitQuickPublicationPlan> ReviewAsync() =>
        Assert.IsType<GitQuickPublicationPlan>((await _publication.PrepareAsync(_checkout, includeCommit: true)).Plan);

    private async Task StageAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "staged payload");
        await Git(_checkout, "add", "--", "tracked.txt");
    }

    private async Task InitializeAsync()
    {
        _checkout = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "checkout")).FullName;
        _remote = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "target.git")).FullName;
        await Git(_checkout, "init", "-b", "current");
        await Git(_remote, "init", "--bare");
        _checkout = await Git(_checkout, "rev-parse", "--show-toplevel");
        _remote = await Git(_remote, "rev-parse", "--absolute-git-dir");
        await Git(_checkout, "config", "user.name", "Fixture");
        await Git(_checkout, "config", "user.email", "fixture@example.invalid");
        await Git(_checkout, "config", "commit.gpgsign", "false");
        await File.WriteAllTextAsync(Path.Combine(_checkout, "tracked.txt"), "initial");
        await Git(_checkout, "add", "--", "tracked.txt");
        await Git(_checkout, "commit", "-m", "fixture");
        await Git(_checkout, "remote", "add", "target", _remote);
        await Git(_checkout, "push", "-u", "target", "HEAD:refs/heads/review");
        _before = await Git(_checkout, "rev-parse", "HEAD");
    }

    private static async Task<string> Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_ALLOW_PROTOCOL"] = "file";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await ProjectMachine.RunProcessAsync(start, null, timeout.Token);
        Assert.True(result.ExitCode == 0, result.StdErr);
        return result.StdOut.TrimEnd('\r', '\n');
    }

    public void Dispose() => _sandbox.Delete(recursive: true);
}
