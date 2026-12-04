using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderTurnClockTests
{
    [Fact]
    public void StopsAtProviderCompletionBeforeLocalFinalizationAndIgnoresWallClockJumps()
    {
        var source = new TestTimeProvider();
        var timing = new ProviderTurnClock(source);
        source.Advance(TimeSpan.FromSeconds(20)); // preparation
        timing.Start();
        Assert.Equal(source.GetLocalNow(), timing.StartedAt);
        source.Advance(TimeSpan.FromMilliseconds(1750));
        source.WallTime = source.WallTime.AddHours(-2);
        timing.MarkProviderCompleted();
        var completedAt = source.GetUtcNow();
        source.Advance(TimeSpan.FromSeconds(8)); // provider stream teardown
        timing.BeginLocalSettlement();
        var settlementStartedAt = source.GetUtcNow();
        source.Advance(TimeSpan.FromSeconds(3)); // local settlement
        timing.MarkProviderCompleted();
        timing.BeginLocalSettlement();
        Assert.Equal(1750, timing.DurationMilliseconds);
        Assert.Equal(completedAt, timing.ProviderCompletedAt);
        Assert.Equal(settlementStartedAt, timing.LocalSettlementStartedAt);
    }

    [Fact]
    public void PreparationFailuresHaveNoMeasuredProviderDuration()
    {
        var timing = new ProviderTurnClock(new TestTimeProvider());
        timing.BeginLocalSettlement();
        Assert.Null(timing.StartedAt);
        Assert.Null(timing.DurationMilliseconds);
        Assert.Null(timing.ProviderCompletedAt);
        Assert.NotNull(timing.LocalSettlementStartedAt);
    }

    [Fact]
    public void ProviderSuccessIsNotDowngradedByCancellationDuringTeardown()
    {
        var clock = new ProviderTurnClock(new TestTimeProvider());
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        clock.Start();
        clock.ThrowIfPendingCancellation(token);
        clock.MarkProviderCompleted();
        cancellation.Cancel();

        clock.ThrowIfPendingCancellation(token);
        clock.BeginLocalSettlement();
        Assert.True(clock.ProviderCompleted);
        Assert.NotNull(clock.LocalSettlementStartedAt);
    }

    [Fact]
    public void CancellationBeforeCompletionDoesNotInventProviderSuccess()
    {
        var clock = new ProviderTurnClock(new TestTimeProvider());
        clock.Start();
        Assert.Throws<OperationCanceledException>(() => clock.ThrowIfPendingCancellation(new CancellationToken(true)));
        clock.BeginLocalSettlement();
        Assert.False(clock.ProviderCompleted);
        Assert.NotNull(clock.LocalSettlementStartedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ObservingAQueuedTerminalEventWinsTheLocalStopRaceButOtherEventsDoNot(bool terminal)
    {
        var time = new TestTimeProvider();
        var timing = new ProviderTurnClock(time);
        using var stop = new CancellationTokenSource();
        timing.Start();
        var appliedReply = false;
        var interrupted = false;
        try
        {
            await foreach (var (confirmsCompletion, reply) in FakeProviderStream())
            {
                if (timing.ObserveProviderEvent(confirmsCompletion, stop.Token) && reply is not null)
                    appliedReply = true;
            }
        }
        catch (OperationCanceledException)
        {
            interrupted = true;
        }
        timing.BeginLocalSettlement();

        Assert.True(stop.IsCancellationRequested);
        Assert.Equal(terminal, timing.ProviderCompleted);
        Assert.Equal(terminal, appliedReply);
        Assert.Equal(!terminal, interrupted);
        Assert.Equal(400, timing.DurationMilliseconds);
        Assert.NotNull(timing.LocalSettlementStartedAt);

        async IAsyncEnumerable<(bool Completed, string? Reply)> FakeProviderStream()
        {
            yield return (false, null);
            await Task.Yield();
            time.Advance(TimeSpan.FromMilliseconds(400));
            // The event is ready, but the consumer has not resumed yet.
            var ready = (terminal, "provider response");
            stop.Cancel();
            yield return ready;
        }
    }

    [Fact]
    public async Task OldStoppedStreamCannotOverwriteNewRunOrReuseItsTerminalConfirmation()
    {
        using var stopOld = new CancellationTokenSource();
        using var stopNew = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var old = new ProviderTurnClock(new TestTimeProvider());
        var newer = new ProviderTurnClock(new TestTimeProvider());
        var owner = old;
        var allowOldEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var status = ThreadStatus.Running;
        var displayedReply = "";
        string? displayedSession = null;
        old.Start();
        Dispatch(old, stopOld.Token, new(ProviderStreamEventKind.TextDelta, "old partial"));
        stopOld.Cancel();
        owner = newer;
        newer.Start();
        status = ThreadStatus.Running;
        displayedReply = "";
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.SessionIdentity, "new-session"));
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.TextDelta, "new real reply"));
        var late = DrainOld();
        allowOldEnd.SetResult();
        await late.WaitAsync(timeout.Token);

        Assert.Equal(ThreadStatus.Running, status);
        Assert.Equal("new real reply", displayedReply);
        Assert.Equal("new-session", displayedSession);
        Assert.False(old.ProviderCompleted);
        Assert.False(newer.ProviderCompleted);
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.Completed, "new real reply"));
        Assert.True(newer.ProviderCompleted);
        Assert.Equal(ThreadStatus.Completed, status);

        // The true completion on the current stream also closes its event
        // window: contradictory trailing events cannot rewrite that turn.
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.TextDelta, "late duplicate text"));
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.Error, "late duplicate error"));
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.SessionIdentity, "late-wrong-session"));
        Dispatch(newer, stopNew.Token, new(ProviderStreamEventKind.Completed, "wrong reply"));
        Assert.Equal(ThreadStatus.Completed, status);
        Assert.Equal("new real reply", displayedReply);
        Assert.Equal("new-session", displayedSession);

        async Task DrainOld()
        {
            await allowOldEnd.Task;
            Dispatch(old, stopOld.Token, new(ProviderStreamEventKind.Completed, "stale final reply"));
            Dispatch(old, stopOld.Token, new(ProviderStreamEventKind.SessionIdentity, "stale-session"));
            Dispatch(old, stopOld.Token, new(ProviderStreamEventKind.Error, "stale failure"));
        }

        void Dispatch(ProviderTurnClock clock, CancellationToken token, ProviderStreamEvent evt)
        {
            if (!clock.ObserveProviderEvent(evt.Kind == ProviderStreamEventKind.Completed, token, ReferenceEquals(owner, clock))) return;
            switch (evt.Kind)
            {
                case ProviderStreamEventKind.TextDelta: displayedReply += evt.Text; break;
                case ProviderStreamEventKind.SessionIdentity: displayedSession = evt.Text; break;
                case ProviderStreamEventKind.Completed: status = ThreadStatus.Completed; displayedReply = evt.Text; break;
                case ProviderStreamEventKind.Error: status = ThreadStatus.Failed; break;
            }
        }
    }

    [Fact]
    public void OnlyCancellationAndExpectedStreamShutdownErrorsPreserveConfirmedSuccess()
    {
        var clock = new ProviderTurnClock(new TestTimeProvider());
        var stopped = new CancellationToken(true);
        clock.Start();
        Assert.False(clock.IsCancelledTeardownAfterSuccess(new IOException(), stopped));
        clock.MarkProviderCompleted();
        Assert.True(clock.IsCancelledTeardownAfterSuccess(new IOException("stream closed"), stopped));
        Assert.True(clock.IsCancelledTeardownAfterSuccess(new OperationCanceledException(), stopped));
        Assert.False(clock.IsCancelledTeardownAfterSuccess(new IOException(), CancellationToken.None));
        Assert.False(clock.IsCancelledTeardownAfterSuccess(new InvalidOperationException(), stopped));
    }

    [Fact]
    public void EnginesNoLongerPersistFakeEighteenSecondDurations()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-timing-");
        try
        {
            using var sqlite = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "workspace.db"));
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "test", "");
            foreach (var engine in new IOrchestrationEngine[] { new InMemoryOrchestrationEngine(), sqlite })
            {
                var thread = engine.CreateThread("fixture", "Project", "Timing", selection);
                var unknown = engine.AppendTurn(thread.ThreadId, "sent", "done", selection);
                Assert.Empty(unknown.WorkedDurationLabel);
                Assert.Null(unknown.WorkLog);
                var measured = new TurnWorkLog("2026-12-03T00:00:00Z", 1234, [], "done");
                var completedAt = DateTimeOffset.UnixEpoch.AddSeconds(2);
                var settlementStartedAt = completedAt.AddSeconds(7);
                var execution = new TurnExecutionInfo(selection, null, null,
                    ProviderCompletedAt: completedAt, LocalSettlementStartedAt: settlementStartedAt);
                engine.AppendTurn(thread.ThreadId, "sent", "done", selection, workLog: measured, execution: execution);
                var turns = engine.GetThread(thread.ThreadId)!.Turns;
                Assert.Null(turns[0].Execution?.ProviderCompletedAt);
                Assert.Equal(1234, turns[^1].WorkLog!.DurationMilliseconds);
                Assert.Equal(completedAt, turns[^1].Execution!.ProviderCompletedAt);
                Assert.Equal(settlementStartedAt, turns[^1].Execution!.LocalSettlementStartedAt);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private long _stamp;
        public DateTimeOffset WallTime { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => WallTime;
        public override long GetTimestamp() => _stamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by)
        {
            _stamp += by.Ticks;
            WallTime += by;
        }
    }
}
