using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ContextWindowObservationTests
{
    private static readonly ModelSelection Model = new("local", ProviderDriverKind.Claude, "fixture", "");
    private static readonly DateTimeOffset Noon = new(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Morning = Noon.AddHours(-3);
    private const string Current = "native-current";
    private const string Previous = "native-previous";

    [Fact]
    public void FrozenReportObservationOrderBeatsTurnOrderAndCompletionTime()
    {
        var thread = Thread(
            Turn("first", Usage(Current, 300_000, Noon) with { ProviderCompletedAt = Noon.AddMinutes(5) }),
            Turn("neutral", new(Model, null, null)),
            Turn("last", Usage(Current, 90_000, Morning) with { ProviderCompletedAt = Noon.AddHours(1) }));
        Assert.Equal(300_000L, ContextWindowTokens.LatestRecorded(thread));
    }

    [Fact]
    public void LatestNativeSessionAndScopeStopOlderMeasurementsAndTiesFavorLaterTurn()
    {
        var thread = Thread(
            Turn("old", Usage(Previous, 800_000, Noon.AddHours(5))),
            Turn("same-id-old-scope", Usage(Current, 600_000, Noon.AddHours(4), "older")),
            Turn("tie-first", Usage(Current, 110_000, Morning)),
            Turn("tie-last", Usage(Current, 120_000, Morning.ToOffset(TimeSpan.FromHours(2)))));
        Assert.Equal(120_000L, ContextWindowTokens.LatestRecorded(thread));
    }

    [Fact]
    public void ConfirmedNewSessionWithoutReportCannotResurrectPreviousSession()
    {
        var measured = Turn("old", Usage(Previous, 300_000, Noon));
        var newSession = Turn("new", Identity(Current));
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(measured, newSession)));
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(
            Turn("old-scope", Usage(Current, 300_000, Noon, "old-scope")),
            Turn("new-scope", Identity(Current, "new-scope")))));
    }

    [Fact]
    public void MetadataFreeNeutralAndUsageFailureKeepTheSameOwnedSnapshot()
    {
        var measured = Turn("measured", Usage(Current, 1_150, Noon));
        var neutral = Turn("neutral", new(Model, null, null));
        var failure = Turn("limit", new(Model, null, null, Status: ThreadStatus.Failed,
            UsageLimit: new(Noon.AddHours(1))));
        var namedNeutral = Turn("named-neutral", Identity(Current));
        Assert.Equal(1_150L, ContextWindowTokens.LatestRecorded(Thread(measured, neutral, failure, namedNeutral)));
    }

    [Fact]
    public void ForeignProviderInheritedWakeUnconfirmedAndContradictoryIdentityAreIgnored()
    {
        var original = Turn("valid", Usage(Current, 300_000, Noon));
        var invalidClock = Noon.AddHours(4);
        var differentProvider = Turn("different-provider", Usage(Previous, 999_000, invalidClock) with
        { Selection = Model with { InstanceId = "peer" } });
        var differentDriver = Turn("different-driver", Usage(Previous, 999_000, invalidClock) with
        { Selection = Model with { Driver = ProviderDriverKind.Codex } });
        var inherited = Turn("inherited", Usage(Previous, 999_000, invalidClock)) with { IsInherited = true };
        var wake = Turn("wake", Usage(Previous, 999_000, invalidClock) with { IsAgentWake = true });
        var unconfirmed = Turn("unconfirmed", Usage(Previous, 999_000, invalidClock) with { NativeSessionConfirmed = false });
        var contradictory = Turn("contradictory", Usage(Current, 999_000, invalidClock) with
        { ClaudeContext = new(Previous, 999_000, null, invalidClock) });
        var notStarted = Turn("not-started", Usage(Previous, 999_000, invalidClock) with { Started = false });
        Assert.Equal(300_000L, ContextWindowTokens.LatestRecorded(Thread(original, differentProvider, differentDriver,
            inherited, wake, unconfirmed, contradictory, notStarted)));
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(original) with
        { Selection = Model with { Driver = ProviderDriverKind.Codex } }));
    }

    [Fact]
    public void ConfirmedDistinctIdentityWithMalformedReportStillBoundsHistory()
    {
        var old = Turn("old", Usage(Current, 300_000, Noon));
        var malformed = Turn("new-session-bad-report", Usage(Previous, 999_000, Noon.AddHours(1)) with
        { ClaudeContext = new(Current, 999_000, null, Noon.AddHours(1)) });
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(old, malformed)));
        var wrongScope = Turn("new-scope-bad-report", Usage(Current, 999_000, Noon.AddHours(2), "fresh-scope") with
        { ClaudeContext = new(Previous, 999_000, null, Noon.AddHours(2)) });
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(old, wrongScope)));
    }

    [Fact]
    public void StartedExplicitFreshContextWithoutConfirmedIdentityRetiresPriorMeasurement()
    {
        var old = Turn("old", Usage(Current, 300_000, Noon));
        var fresh = Turn("fresh-pending-identity", new(Model, null, null, FreshContext: true));
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(old, fresh)));
        Assert.Equal(300_000L, ContextWindowTokens.LatestRecorded(Thread(old,
            Turn("unstarted-fresh", new(Model, null, null, FreshContext: true, Started: false)))));
        Assert.Equal(300_000L, ContextWindowTokens.LatestRecorded(Thread(old,
            Turn("wake-fresh", new(Model, null, null, FreshContext: true, IsAgentWake: true)))));
    }

    [Fact]
    public void ConfirmedFreshContextIsABoundaryEvenWithTheSameIdentity()
    {
        var old = Turn("old", Usage(Current, 300_000, Noon));
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(old,
            Turn("fresh", Identity(Current) with { FreshContext = true }))));
        Assert.Equal(12_000L, ContextWindowTokens.LatestRecorded(Thread(old,
            Turn("fresh-measured", Usage(Current, 12_000, Morning) with { FreshContext = true }))));
    }

    [Fact]
    public void InvalidMeasurementDoesNotBecomeAReport()
    {
        var valid = Turn("valid", Usage(Current, 300_000, Morning));
        var missingTime = Turn("missing-time", Usage(Current, 999_000, default));
        var impossibleCount = Turn("impossible-count", Usage(Current, 9_007_199_254_740_992, Noon));
        var failed = Turn("failed", Usage(Current, 999_000, Noon) with { Status = ThreadStatus.Failed });
        Assert.Equal(300_000L, ContextWindowTokens.LatestRecorded(Thread(valid, missingTime, impossibleCount, failed)));
        Assert.Null(ContextWindowTokens.LatestRecorded(Thread(missingTime)));
    }

    [Fact]
    public void HistoricalScanNeverWidensTheExistingSixtyFourTurnBound()
    {
        var old = Turn("old", Usage(Current, 300_000, Noon));
        var neutral = Turn("neutral", new(Model, null, null));
        Assert.Equal(300_000L, ContextWindowTokens.LatestRecorded(
            Thread(new[] { old }.Concat(Enumerable.Repeat(neutral, 63)).ToArray())));
        Assert.Null(ContextWindowTokens.LatestRecorded(
            Thread(new[] { old }.Concat(Enumerable.Repeat(neutral, 64)).ToArray())));
    }

    private static TurnExecutionInfo Identity(string session, string scope = "local") =>
        new(Model, null, null, SessionScope: scope, SessionId: session,
            Status: ThreadStatus.Completed, NativeSessionConfirmed: true);

    private static TurnExecutionInfo Usage(string session, long count, DateTimeOffset observed, string scope = "local") =>
        Identity(session, scope) with { ClaudeContext = new(session, count, null, observed) };

    private static ChatTurnRecord Turn(string id, TurnExecutionInfo execution) =>
        new(id, "question", "answer", "", "", "", "", [], [], Execution: execution);

    private static ThreadRecord Thread(params ChatTurnRecord[] turns) =>
        new("fixture", "project", "Fixture", "F", "Context", "Local", ThreadStatus.Completed,
            "", Model, RuntimeMode.Auto, InteractionMode.Default, false, false, [Model.Driver], turns);
}
