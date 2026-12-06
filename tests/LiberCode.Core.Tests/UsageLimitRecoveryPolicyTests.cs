using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UsageLimitRecoveryPolicyTests
{
    private static readonly DateTimeOffset Failed = DateTimeOffset.Parse("2026-12-06T13:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);
    private static readonly ModelSelection Selection = new("instance", ProviderDriverKind.Codex, "model", "high");
    private static readonly UsageLimitResumeAnchor Anchor = new("native-id", "exact-scope", Failed,
        RuntimeMode.ApprovalRequired, InteractionMode.Default);

    private static ThreadRecord Failure(DateTimeOffset? reset, UsageLimitResumeAnchor? anchor)
    {
        var execution = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Failed,
            UsageLimit: new(reset, ObservedAt: Failed), UsageLimitAnchor: anchor);
        return new("thread", "project", "project", "p", "thread", "local", ThreadStatus.Failed, "",
            Selection, RuntimeMode.ApprovalRequired, InteractionMode.Default, false, false, [Selection.Driver],
            [new("turn", "hello", "partial reply", "Codex", "model", "", "", [], [], Execution: execution)]);
    }

    [Fact]
    public void CandidateBindsLatestTurnSelectionAndExactRoute()
    {
        var thread = Failure(Failed.AddHours(1), Anchor);
        var candidate = Assert.IsType<UsageLimitRecoveryCandidate>(UsageLimitRecoveryPolicy.GetCandidate(thread, Failed));
        Assert.Equal("turn", candidate.SourceTurnId);
        Assert.True(UsageLimitRecoveryPolicy.MatchesRoute(candidate, Anchor.SessionScope, Selection));
        Assert.False(UsageLimitRecoveryPolicy.MatchesRoute(candidate, "changed", Selection));
        Assert.False(UsageLimitRecoveryPolicy.MatchesRoute(candidate, Anchor.SessionScope, Selection with { InstanceId = "other" }));
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(thread with { IsSettled = true }, Failed));
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(thread with { Selection = Selection with { ModelId = "different" } }, Failed));
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(thread with { Status = ThreadStatus.Running }, Failed));
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(thread with { Turns = [.. thread.Turns, thread.Turns[0] with { Execution = null }] }, Failed));
    }

    [Fact]
    public void StaleUnknownAndUnverifiedResetsAreNotActionable()
    {
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(Failure(null, Anchor), Failed));
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(Failure(Failed, Anchor), Failed));
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(Failure(Failed.AddHours(1), null), Failed)?.Anchor);
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(Failure(Failed.AddHours(1), Anchor with { SessionId = "-flag" }), Failed)?.Anchor);
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(Failure(Failed.AddHours(1), Anchor), Failed.AddHours(26)));
        Assert.NotNull(UsageLimitRecoveryPolicy.GetCandidate(Failure(Failed.AddHours(1), Anchor), Failed.AddHours(2)));
    }
}
