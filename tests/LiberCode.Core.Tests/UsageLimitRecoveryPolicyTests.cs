using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UsageLimitRecoveryPolicyTests
{
    private static readonly DateTimeOffset Failed = DateTimeOffset.Parse("2026-12-06T13:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);
    private static readonly ModelSelection Selection = new("instance", ProviderDriverKind.Codex, "model", "high");
    private static readonly string Proof = new('A', 64);
    private static readonly UsageLimitResumeAnchor Anchor = new("native-id", "exact-scope", Failed,
        RuntimeMode.ApprovalRequired, InteractionMode.Default, Proof);

    private static ThreadRecord Failure(DateTimeOffset? reset, UsageLimitResumeAnchor? anchor)
    {
        var execution = new TurnExecutionInfo(Selection, null, null, SessionId: anchor?.SessionId,
            SessionScope: anchor?.SessionScope, Status: ThreadStatus.Failed,
            UsageLimit: new(reset, ObservedAt: Failed), UsageLimitAnchor: anchor, NativeSessionConfirmed: anchor is not null);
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
        Assert.True(UsageLimitRecoveryPolicy.MatchesRoute(candidate, Anchor.SessionScope, Selection, Proof));
        Assert.False(UsageLimitRecoveryPolicy.MatchesRoute(candidate, "changed", Selection, Proof));
        Assert.False(UsageLimitRecoveryPolicy.MatchesRoute(candidate, Anchor.SessionScope, Selection with { InstanceId = "other" }, Proof));
        Assert.False(UsageLimitRecoveryPolicy.MatchesRoute(candidate, Anchor.SessionScope, Selection, new string('B', 64)));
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
    [Fact]
    public void AnAnchorAloneDoesNotProveTheNativeSessionOrTrustedObservation()
    {
        var thread = Failure(Failed.AddHours(1), Anchor);
        var turn = Assert.Single(thread.Turns);
        var execution = turn.Execution!;
        foreach (var invalid in new[]
        {
            execution with { NativeSessionConfirmed = false },
            execution with { SessionId = "another-native-id" },
            execution with { SessionScope = "another-credential-scope" },
            execution with { UsageLimitAnchor = Anchor with { FailedAt = Failed.AddMinutes(-1) } },
            execution with { UsageLimitAnchor = Anchor with { CredentialProof = null } },
        })
        {
            var candidate = UsageLimitRecoveryPolicy.GetCandidate(thread with { Turns = [turn with { Execution = invalid }] }, Failed);
            Assert.NotNull(candidate); // Can still display the supplied reset; it grants no right to dispatch.
            Assert.Null(candidate.Anchor);
        }
        Assert.Null(UsageLimitRecoveryPolicy.GetCandidate(thread, Failed.AddSeconds(-1)));
    }
}
