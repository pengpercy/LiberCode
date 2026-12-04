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
    public async Task AmbiguousCreateWithAStaleEmptyLookupWaitsForExactRecoveryInsteadOfCreatingAgain()
    {
        await InitializeAsync();
        var fake = new FakePublisher { LosePullRequestReply = true };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        var ambiguous = await service.ContinueAsync(plan);
        Assert.True(ambiguous.PushVerified);
        Assert.Equal(GitPublicationStop.PullRequestUnconfirmed, ambiguous.Stop);
        Assert.Equal(PullRequest, fake.Existing);

        fake.HideExisting = true;
        foreach (var receipt in new[] { plan, ambiguous })
        {
            var waiting = await service.ContinueAsync(receipt);
            Assert.True(waiting.PushVerified);
            Assert.Equal(GitPublicationStop.PullRequestReconciliationRequired, waiting.Stop);
            Assert.Null(waiting.PullRequest);
        }

        fake.HideExisting = false;
        fake.ChangeHeadIdentity = (_, actual) => actual with { Endpoint = "https://github.com/team/not-the-target.git" };
        Assert.Equal(GitPublicationStop.RemoteReadFailed, (await service.ContinueAsync(plan)).Stop);
        fake.ChangeHeadIdentity = null;
        fake.ChangeLookupIdentity = identity => identity with { HeadRepository = "github.com/wrong/fork" };
        Assert.Equal(GitPublicationStop.PullRequestLookupFailed, (await service.ContinueAsync(plan)).Stop);
        fake.ChangeLookupIdentity = null;
        var complete = await service.ContinueAsync(plan);
        Assert.Equal(GitPublicationStage.Complete, complete.Stage);
        Assert.Equal(PullRequest, complete.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Theory]
    [InlineData("wrong-identity")]
    [InlineData("missing-identity")]
    [InlineData("no-proof")]
    public async Task NegativeCreateReplyOnlyAllowsAWriteRetryWithExactProofOfNoMutation(string defect)
    {
        await InitializeAsync();
        var fake = new FakePublisher
        {
            FailPullRequest = true,
            NegativeCreateReply = identity => defect switch
            {
                "wrong-identity" => new(false, Identity: identity with { BaseRef = "refs/heads/not-approved" })
                    { CreateDefinitelyNotApplied = true },
                "missing-identity" => new(false) { CreateDefinitelyNotApplied = true },
                _ => new(false, Identity: identity)
            }
        };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        var rejected = await service.ContinueAsync(plan);
        Assert.Equal(GitPublicationStop.PullRequestUnconfirmed, rejected.Stop);
        Assert.True(rejected.PushVerified);

        fake.FailPullRequest = false;
        Assert.Equal(GitPublicationStop.PullRequestReconciliationRequired, (await service.ContinueAsync(plan)).Stop);
        Assert.Equal(GitPublicationStop.PullRequestReconciliationRequired, (await service.ContinueAsync(rejected)).Stop);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
        Assert.Null(fake.Existing);
    }

    [Fact]
    public async Task CancelledCreateTransportRemainsAmbiguousEvenWhenRetryUsesTheOriginalReceipt()
    {
        await InitializeAsync();
        using var cancelled = new CancellationTokenSource();
        var fake = new FakePublisher
        {
            BeforeOpenPullRequest = token =>
            {
                cancelled.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ContinueAsync(plan, cancelled.Token));
        fake.BeforeOpenPullRequest = null;
        var retry = await service.ContinueAsync(plan);
        Assert.True(retry.PushVerified);
        Assert.Equal(GitPublicationStop.PullRequestReconciliationRequired, retry.Stop);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Fact]
    public async Task MatchingHostedPrDoesNotVerifyIfPublishedBranchMovesDuringLookup()
    {
        await InitializeAsync();
        var fake = new FakePublisher { LosePullRequestReply = true };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        Assert.Equal(GitPublicationStop.PullRequestUnconfirmed, (await service.ContinueAsync(plan)).Stop);

        fake.DuringFind = () =>
        {
            fake.Published = new string('a', 40);
            return Task.CompletedTask;
        };
        var changed = await service.ContinueAsync(plan);
        Assert.True(changed.PushVerified);
        Assert.Equal(GitPublicationStop.PublishedHeadChanged, changed.Stop);
        Assert.Null(changed.PullRequest);

        fake.DuringFind = null;
        fake.Published = plan.Target.Commit;
        Assert.Equal(PullRequest, (await service.ContinueAsync(plan)).PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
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
    public async Task StaleReceiptStopsBeforeOpeningPrWhenLocalBranchChangesDuringFinalRemoteProbe()
    {
        await InitializeAsync();
        var fake = new FakePublisher { FailPullRequest = true };
        var service = new GitPublicationWorkflow(fake);
        var stale = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        Assert.True((await service.ContinueAsync(stale)).PushVerified);

        fake.FailPullRequest = false;
        var finalProbe = fake.ReadCalls + 2;
        fake.AfterRead = count => count == finalProbe
            ? Git("switch", "-c", "other-branch-during-final-probe")
            : Task.CompletedTask;
        var retry = await service.ContinueAsync(stale);

        Assert.Equal(GitPublicationStage.PullRequest, retry.Stage);
        Assert.Equal(GitPublicationStop.TargetChanged, retry.Stop);
        Assert.True(retry.PushVerified);
        Assert.Null(retry.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
        Assert.Equal("other-branch-during-final-probe", await Git("branch", "--show-current"));
        Assert.Equal(stale.Target.Commit, await Git("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task StaleReceiptDoesNotClaimAnExistingPrWhenLocalBranchChangesDuringLookup()
    {
        await InitializeAsync();
        var fake = new FakePublisher { FailPullRequest = true };
        var service = new GitPublicationWorkflow(fake);
        var stale = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        Assert.True((await service.ContinueAsync(stale)).PushVerified);

        fake.Existing = PullRequest;
        fake.DuringFind = () => Git("switch", "-c", "other-branch-during-pr-lookup");
        var retry = await service.ContinueAsync(stale);

        Assert.Equal(GitPublicationStage.PullRequest, retry.Stage);
        Assert.Equal(GitPublicationStop.TargetChanged, retry.Stop);
        Assert.True(retry.PushVerified);
        Assert.Null(retry.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Fact]
    public async Task ReplacedLinkedCheckoutAtSamePathBranchAndCommitCannotContinueStaleVerifiedPush()
    {
        await InitializeAsync();
        await Git("switch", "-c", "fixture-main");
        var linked = Path.Combine(_checkout.FullName, "linked");
        var moved = Path.Combine(_checkout.FullName, "moved");
        await Git("worktree", "add", "--", linked, Intent.LocalBranch);
        var oldMetadata = await GitAt(linked, "rev-parse", "--absolute-git-dir");

        var fake = new FakePublisher { FailPullRequest = true };
        var service = new GitPublicationWorkflow(fake);
        var stale = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(linked, Intent));
        Assert.True((await service.ContinueAsync(stale)).PushVerified);
        var readCalls = fake.ReadCalls;

        await Git("worktree", "move", "--", linked, moved);
        await GitAt(moved, "switch", "-c", "different-linked-branch");
        await Git("worktree", "add", "--", linked, Intent.LocalBranch);
        Assert.Equal(stale.Target.Commit, await GitAt(linked, "rev-parse", "HEAD"));
        Assert.Equal(Intent.LocalBranch, await GitAt(linked, "branch", "--show-current"));
        Assert.NotEqual(oldMetadata, await GitAt(linked, "rev-parse", "--absolute-git-dir"));

        var retry = await service.ContinueAsync(stale);
        Assert.Equal(GitPublicationStage.PullRequest, retry.Stage);
        Assert.Equal(GitPublicationStop.TargetChanged, retry.Stop);
        Assert.True(retry.PushVerified);
        Assert.Equal(readCalls, fake.ReadCalls);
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

    [Theory]
    [InlineData("head-repository")]
    [InlineData("head-ref")]
    [InlineData("base-repository")]
    [InlineData("base-ref")]
    [InlineData("missing")]
    public async Task ExistingLinkInApprovedRepositoryNeedsMatchingHostedIdentity(string changed)
    {
        await InitializeAsync();
        var fake = new FakePublisher { Existing = PullRequest, ChangeLookupIdentity = identity => changed switch
        {
            "head-repository" => identity with { HeadRepository = "github.com/another/fork" },
            "head-ref" => identity with { HeadRef = "refs/heads/feat/other" },
            "base-repository" => identity with { BaseRepository = "github.com/another/project" },
            "base-ref" => identity with { BaseRef = "refs/heads/Main" },
            _ => null
        }};
        var service = new GitPublicationWorkflow(fake);
        var original = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));

        var rejected = await service.ContinueAsync(original);
        Assert.Equal(GitPublicationStage.PullRequest, rejected.Stage);
        Assert.Equal(GitPublicationStop.PullRequestLookupFailed, rejected.Stop);
        Assert.Null(rejected.PullRequest);
        Assert.True(rejected.PushVerified);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(0, fake.PullRequestCalls);

        fake.ChangeLookupIdentity = null;
        var verified = await service.ContinueAsync(original);
        Assert.Equal(GitPublicationStage.Complete, verified.Stage);
        Assert.Equal(PullRequest, verified.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(0, fake.PullRequestCalls);
        Assert.Equal(2, fake.FindPullRequestCalls);
    }

    [Fact]
    public async Task ForkPullRequestMustMatchPublishedRefNotLocalBranchAndUseSeparateBaseRepository()
    {
        await InitializeAsync();
        var intent = Intent with { RemoteBranch = "publish/approved", PullRequestRepository = "github.com/upstream/project" };
        var link = new Uri("https://github.com/upstream/project/pull/21");
        var fake = new FakePublisher
        {
            ExpectedIntent = intent,
            Existing = link,
            ChangeLookupIdentity = identity => identity with { HeadRef = "refs/heads/feat/retry" }
        };
        var service = new GitPublicationWorkflow(fake);
        var original = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, intent));
        Assert.Equal(GitPublicationStop.PullRequestLookupFailed, (await service.ContinueAsync(original)).Stop);

        fake.ChangeLookupIdentity = null;
        var verified = await service.ContinueAsync(original);
        Assert.Equal(GitPublicationStage.Complete, verified.Stage);
        Assert.Equal(link, verified.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(0, fake.PullRequestCalls);
    }

    [Fact]
    public async Task OpenReplyWithDifferentBaseRefIsNotAcceptedAndRetryReusesVerifiedLookup()
    {
        await InitializeAsync();
        var fake = new FakePublisher { ChangeOpenIdentity = identity => identity with { BaseRef = "refs/heads/wrong" } };
        var service = new GitPublicationWorkflow(fake);
        var original = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, Intent));
        var rejected = await service.ContinueAsync(original);

        Assert.Equal(GitPublicationStage.PullRequest, rejected.Stage);
        Assert.Equal(GitPublicationStop.PullRequestUnconfirmed, rejected.Stop);
        Assert.True(rejected.PushVerified);
        Assert.Null(rejected.PullRequest);

        var verified = await service.ContinueAsync(original);
        Assert.Equal(GitPublicationStage.Complete, verified.Stage);
        Assert.Equal(PullRequest, verified.PullRequest);
        Assert.Equal(1, fake.PushCalls);
        Assert.Equal(1, fake.PullRequestCalls);
    }

    [Theory]
    [InlineData("endpoint", false)]
    [InlineData("ref", false)]
    [InlineData("missing", false)]
    [InlineData("endpoint", true)]
    [InlineData("ref", true)]
    [InlineData("missing", true)]
    public async Task MatchingCommitWithoutExactRemoteHeadScopeCannotConfirmPublication(string mismatch, bool afterPush)
    {
        await InitializeAsync();
        var intent = Intent with { RemoteBranch = "publish/approved", PullRequestRepository = null, BaseBranch = null };
        var fake = new FakePublisher { ExpectedIntent = intent };
        var service = new GitPublicationWorkflow(fake);
        var plan = Assert.IsType<GitPublicationReceipt>(await service.CaptureAsync(_checkout.FullName, intent));

        if (!afterPush) fake.Published = plan.Target.Commit;
        fake.ChangeHeadIdentity = (call, actual) => !afterPush || call == 2 ? mismatch switch
        {
            "endpoint" => actual with { Endpoint = "https://github.com/team/wrong.git" },
            "ref" => actual with { FullRef = "refs/heads/feat/retry" },
            _ => null
        } : actual;

        var unconfirmed = await service.ContinueAsync(plan);
        Assert.Equal(GitPublicationStage.Push, unconfirmed.Stage);
        Assert.False(unconfirmed.PushVerified);
        Assert.Null(unconfirmed.PullRequest);
        Assert.Equal(afterPush ? GitPublicationStop.PushUnconfirmed : GitPublicationStop.RemoteReadFailed, unconfirmed.Stop);
        Assert.Equal(afterPush ? 1 : 0, fake.PushCalls);

        fake.ChangeHeadIdentity = null;
        var confirmed = await service.ContinueAsync(unconfirmed);
        Assert.Equal(GitPublicationStage.Complete, confirmed.Stage);
        Assert.True(confirmed.PushVerified);
        Assert.Equal(afterPush ? 1 : 0, fake.PushCalls); // Scoped recheck, never a duplicate push.
        Assert.Equal(0, fake.FindPullRequestCalls);
        Assert.Equal(0, fake.PullRequestCalls);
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

    private Task<string> Git(params string[] arguments) => GitAt(_checkout.FullName, arguments);

    private static async Task<string> GitAt(string directory, params string[] arguments)
    {
        var response = await ProjectMachine.Local.RunAsync(directory, "git", arguments, CancellationToken.None);
        Assert.True(response.ExitCode == 0, response.StdErr);
        return response.StdOut.Trim();
    }

    private sealed class FakePublisher : IGitPublicationBackend
    {
        public GitPublicationIntent ExpectedIntent = Intent;
        public string? Published;
        public Uri? Existing;
        public int ReadCalls, PushCalls, FindPullRequestCalls, PullRequestCalls;
        public bool FailPush, FailPullRequest, LosePushReply, LosePullRequestReply, ThrowOnRead, ThrowOnLookup, HideExisting;
        public Func<CancellationToken, Task>? BeforeOpenPullRequest;
        public Func<int, Task>? AfterRead;
        public Func<Task>? DuringFind;
        public Func<int, GitPublishedHeadIdentity, GitPublishedHeadIdentity?>? ChangeHeadIdentity;
        public Func<GitPublishedPullRequestIdentity, GitPublishedPullRequestIdentity?>? ChangeLookupIdentity, ChangeOpenIdentity;
        public Func<GitPublishedPullRequestIdentity, GitPublishedPullRequest>? NegativeCreateReply;

        public async Task<GitPublishedHead> ReadHeadAsync(GitPublicationTarget target, CancellationToken token)
        {
            ReadCalls++;
            if (ThrowOnRead) throw new IOException("private transport error");
            var identity = new GitPublishedHeadIdentity(Remote, $"refs/heads/{ExpectedIntent.RemoteBranch}");
            var snapshot = new GitPublishedHead(true, Published,
                ChangeHeadIdentity is null ? identity : ChangeHeadIdentity(ReadCalls, identity));
            if (AfterRead is { } after) await after(ReadCalls);
            return snapshot;
        }

        public Task PushAsync(GitPublicationTarget target, string? previouslyObservedHead, CancellationToken token)
        {
            PushCalls++;
            Assert.Equal(Remote, target.PushEndpoint);
            Assert.Equal(ExpectedIntent.RemoteBranch, target.Intent.RemoteBranch);
            Assert.Equal(Published, previouslyObservedHead);
            if (FailPush) throw new IOException("private transport error");
            Published = target.Commit;
            if (LosePushReply) throw new IOException("lost response");
            return Task.CompletedTask;
        }

        public async Task<GitPublishedPullRequest> FindOpenPullRequestAsync(GitPublicationTarget target, CancellationToken token)
        {
            FindPullRequestCalls++;
            Assert.Equal(ExpectedIntent, target.Intent);
            if (ThrowOnLookup) throw new IOException("private transport error");
            if (DuringFind is { } during) await during();
            if (Existing is null || HideExisting) return new(true);
            var identity = HostedIdentity(target);
            return new(true, Existing, ChangeLookupIdentity is null ? identity : ChangeLookupIdentity(identity));
        }

        public async Task<GitPublishedPullRequest> OpenPullRequestAsync(GitPublicationTarget target, CancellationToken token)
        {
            PullRequestCalls++;
            Assert.Equal(ExpectedIntent, target.Intent);
            if (BeforeOpenPullRequest is { } pause) await pause(token);
            if (FailPullRequest)
            {
                var rejectedIdentity = HostedIdentity(target);
                return NegativeCreateReply?.Invoke(rejectedIdentity)
                    ?? new(false, Identity: rejectedIdentity) { CreateDefinitelyNotApplied = true };
            }
            Existing = PullRequest;
            if (LosePullRequestReply) throw new IOException("lost response");
            var identity = HostedIdentity(target);
            return new(true, Existing, ChangeOpenIdentity is null ? identity : ChangeOpenIdentity(identity));
        }

        private static GitPublishedPullRequestIdentity HostedIdentity(GitPublicationTarget target) => new(
            target.PushRepository, $"refs/heads/{target.Intent.RemoteBranch}",
            target.Intent.PullRequestRepository!, $"refs/heads/{target.Intent.BaseBranch}");
    }

    public void Dispose() => _checkout.Delete(recursive: true);
}
