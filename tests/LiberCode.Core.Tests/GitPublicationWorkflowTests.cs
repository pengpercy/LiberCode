using LiberCode.Core.Git;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitPublicationWorkflowTests : IDisposable
{
    private const string Remote = "https://github.com/team/project.git";
    private static readonly Uri PullRequest = new("https://github.com/team/project/pull/12");
    private static readonly GitPublicationIntent Intent = new("feat/retry", "origin", "feat/retry", "github.com/team/project", "main");
    private readonly DirectoryInfo _checkout = Directory.CreateTempSubdirectory("libercode-git-publication-");

    [Fact]
    public async Task PushAndPrFailuresResumeOnlyTheUnfinishedStageAndNeverMakeAnotherCommit()
    {
        await InitializeAsync();
        var fake = new FakePublisher { FailPush = true };
        var service = new GitPublicationWorkflow(fake);
        var initial = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        Assert.Equal(Remote, initial.Target.PushEndpoint);
        Assert.Equal("github.com/team/project", initial.Target.PushRepository);
        Assert.Equal("1", await Git("rev-list", "--count", "HEAD"));

        var pushFailure = await service.ContinueAsync(initial);
        Assert.Equal(GitPublicationStage.Push, pushFailure.Stage);
        Assert.Equal(GitPublicationStop.PushUnconfirmed, pushFailure.Stop);
        Assert.False(pushFailure.PushVerified);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(0, fake.PullRequestCalls);

        fake.FailPush = false;
        fake.FailPullRequest = true;
        var prFailure = await service.ContinueAsync(pushFailure);
        Assert.Equal(GitPublicationStage.PullRequest, prFailure.Stage);
        Assert.Equal(GitPublicationStop.PullRequestUnconfirmed, prFailure.Stop);
        Assert.True(prFailure.PushVerified);
        Assert.Equal(2, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);

        fake.FailPullRequest = false;
        var complete = await service.ContinueAsync(prFailure);
        Assert.Equal(GitPublicationStage.Complete, complete.Stage);
        Assert.Equal(PullRequest, complete.PullRequest);
        Assert.Equal(2, fake.PushCalls);
        Assert.Equal(2, fake.PullRequestCalls);
        Assert.Equal(initial.Target.Commit, await Git("rev-parse", "HEAD"));
        Assert.Equal("feat/retry", await Git("branch", "--show-current"));
        Assert.Equal("1", await Git("rev-list", "--count", "HEAD"));
        Assert.Same(complete, await service.ContinueAsync(complete));
    }

    [Fact]
    public async Task LostTransportReplyDoesNotRepushOrOpenADuplicatePr()
    {
        await InitializeAsync();
        var fake = new FakePublisher { LosePushReply = true, LosePullRequestReply = true };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        var failure = await service.ContinueAsync(plan);
        Assert.True(failure.PushVerified);
        Assert.Equal(GitPublicationStop.PullRequestUnconfirmed, failure.Stop);
        var retryEvenFromOriginalReceipt = await service.ContinueAsync(plan);
        Assert.Equal(PullRequest, retryEvenFromOriginalReceipt.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
        Assert.Equal(2, fake.FindPullRequestCalls);
    }

    [Fact]
    public async Task ConcurrentRetriesOfAConfirmedReceiptOpenAtMostOnePullRequest()
    {
        await InitializeAsync();
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fake = new FakePublisher
        {
            BeforeOpenPullRequest = async token =>
            {
                opening.TrySetResult();
                await release.Task.WaitAsync(token);
            }
        };
        // A second workflow façade can continue the same captured confirmation.
        var service = new GitPublicationWorkflow(fake);
        var other = new GitPublicationWorkflow(fake);
        var receipt = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        using var fixtureTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var first = service.ContinueAsync(receipt, fixtureTimeout.Token);
        Task<GitPublicationReceipt> sibling;
        try
        {
            await opening.Task.WaitAsync(fixtureTimeout.Token);
            sibling = other.ContinueAsync(receipt, fixtureTimeout.Token);
            using var stop = new CancellationTokenSource();
            var cancelled = other.ContinueAsync(receipt, stop.Token);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cancelled);
        }
        finally { release.TrySetResult(); }

        var verified = await first;
        Assert.Equal(PullRequest, verified.PullRequest);
        Assert.Same(verified, await sibling);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
        Assert.Equal(1, fake.FindPullRequestCalls);

        await Git("switch", "-c", "different");
        Assert.Equal(GitPublicationStop.TargetChanged, (await service.ContinueAsync(receipt)).Stop);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Fact]
    public async Task RetryingTheOriginalReceiptCannotRepushAfterPushWasVerified()
    {
        await InitializeAsync();
        var fake = new FakePublisher { FailPullRequest = true };
        var service = new GitPublicationWorkflow(fake);
        var original = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        Assert.True((await service.ContinueAsync(original)).PushVerified);

        fake.Published = new string('a', 40);
        fake.FailPullRequest = false;
        var retry = await service.ContinueAsync(original);

        Assert.Equal(GitPublicationStage.PullRequest, retry.Stage);
        Assert.Equal(GitPublicationStop.PublishedHeadChanged, retry.Stop);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Fact]
    public async Task ChangedCheckoutHeadOrEffectiveDestinationStopsBeforeAnyExternalAction()
    {
        await InitializeAsync();
        var fake = new FakePublisher();
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));

        await Git("remote", "set-url", "--push", "origin", "https://github.com/wrong/destination.git");
        Assert.Equal(GitPublicationStop.TargetChanged, (await service.ContinueAsync(plan)).Stop);
        await Git("remote", "set-url", "--push", "origin", Remote);
        await Git("switch", "-c", "different");
        Assert.Equal(GitPublicationStop.TargetChanged, (await service.ContinueAsync(plan)).Stop);
        await Git("switch", "feat/retry");
        await Git("commit", "--allow-empty", "-m", "a different HEAD on the original branch");
        Assert.Equal(GitPublicationStop.TargetChanged, (await service.ContinueAsync(plan)).Stop);
        Assert.Equal(0, fake.ReadCalls);
        Assert.Equal(0, fake.PushCalls);
        Assert.Equal(0, fake.PullRequestCalls);
    }

    [Fact]
    public async Task PrOnlyRetryRefusesMovedRemoteBranchAndUnreadableOrWrongRepoLookup()
    {
        await InitializeAsync();
        var fake = new FakePublisher { FailPullRequest = true };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        var pr = await service.ContinueAsync(plan);
        Assert.True(pr.PushVerified);
        fake.Published = new string('a', 40);
        Assert.Equal(GitPublicationStop.PublishedHeadChanged, (await service.ContinueAsync(pr)).Stop);
        fake.Published = plan.Target.Commit;
        fake.ThrowOnRead = true;
        Assert.Equal(GitPublicationStop.RemoteReadFailed, (await service.ContinueAsync(pr)).Stop);
        fake.ThrowOnRead = false;
        fake.ThrowOnLookup = true;
        Assert.Equal(GitPublicationStop.PullRequestLookupFailed, (await service.ContinueAsync(pr)).Stop);
        fake.ThrowOnLookup = false;
        fake.Existing = new("https://github.com/other/project/pull/12");
        Assert.Equal(GitPublicationStop.PullRequestLookupFailed, (await service.ContinueAsync(pr)).Stop);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Fact]
    public async Task CaptureRejectsMultiplePushDestinationsCredentialsAndUnconfirmedPrBase()
    {
        await InitializeAsync();
        var service = new GitPublicationWorkflow(new FakePublisher());
        Assert.Null(await service.CaptureAsync(_checkout.FullName, Intent with { LocalBranch = "wrong" }));
        Assert.Null(await service.CaptureAsync(_checkout.FullName, Intent with { BaseBranch = null }));
        Assert.Null(await service.CaptureAsync(_checkout.FullName, Intent with { PullRequestRepository = "example.com/team/project" }));

        await Git("remote", "set-url", "--push", "origin", "https://opaque:credential@github.com/team/project.git");
        Assert.Null(await service.CaptureAsync(_checkout.FullName, Intent));
        await Git("remote", "set-url", "--push", "origin", Remote);
        await Git("remote", "set-url", "--add", "--push", "origin", "git@github.com:another/project.git");
        Assert.Null(await service.CaptureAsync(_checkout.FullName, Intent));
    }

    private async Task InitializeAsync()
    {
        await Git("init", "-b", "feat/retry");
        await Git("config", "user.name", "Fixture");
        await Git("config", "user.email", "fixture@example.invalid");
        await Git("config", "commit.gpgsign", "false");
        await Git("config", "core.hooksPath", Path.Combine(_checkout.FullName, ".disabled-test-hooks"));
        await Git("commit", "--allow-empty", "-m", "existing commit");
        await Git("remote", "add", "origin", Remote);
    }

    private async Task<string> Git(params string[] arguments)
    {
        var response = await ProjectMachine.Local.RunAsync(_checkout.FullName, "git", arguments, CancellationToken.None);
        Assert.True(response.ExitCode == 0, response.StdErr);
        return response.StdOut.Trim();
    }

    private sealed class FakePublisher : IGitPublicationBackend
    {
        public string? Published;
        public Uri? Existing;
        public int ReadCalls, PushCalls, FindPullRequestCalls, PullRequestCalls;
        public bool FailPush, FailPullRequest, LosePushReply, LosePullRequestReply, ThrowOnRead, ThrowOnLookup;
        public Func<CancellationToken, Task>? BeforeOpenPullRequest;

        public Task<GitPublishedHead> ReadHeadAsync(GitPublicationTarget target, CancellationToken token)
        {
            ReadCalls++;
            if (ThrowOnRead) throw new IOException("private transport error");
            return Task.FromResult(new GitPublishedHead(true, Published));
        }

        public Task PushAsync(GitPublicationTarget target, string? previouslyObservedHead, CancellationToken token)
        {
            PushCalls++;
            Assert.Equal(Remote, target.PushEndpoint);
            Assert.Equal(Intent.RemoteBranch, target.Intent.RemoteBranch);
            Assert.Equal(Published, previouslyObservedHead);
            if (FailPush) throw new IOException("private transport error");
            Published = target.Commit;
            if (LosePushReply) throw new IOException("lost response");
            return Task.CompletedTask;
        }

        public Task<GitPublishedPullRequest> FindOpenPullRequestAsync(GitPublicationTarget target, CancellationToken token)
        {
            FindPullRequestCalls++;
            Assert.Equal(Intent, target.Intent);
            if (ThrowOnLookup) throw new IOException("private transport error");
            return Task.FromResult(new GitPublishedPullRequest(true, Existing));
        }

        public async Task<GitPublishedPullRequest> OpenPullRequestAsync(GitPublicationTarget target, CancellationToken token)
        {
            PullRequestCalls++;
            Assert.Equal(Intent, target.Intent);
            if (BeforeOpenPullRequest is { } pause) await pause(token);
            if (FailPullRequest) return new(false);
            Existing = PullRequest;
            if (LosePullRequestReply) throw new IOException("lost response");
            return new(true, Existing);
        }
    }

    public void Dispose() => _checkout.Delete(recursive: true);
}
