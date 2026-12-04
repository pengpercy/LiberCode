using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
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
        timing.Stop();
        source.Advance(TimeSpan.FromSeconds(8)); // after provider completion
        timing.Stop();
        Assert.Equal(1750, timing.DurationMilliseconds);
    }

    [Fact]
    public void PreparationFailuresHaveNoMeasuredProviderDuration()
    {
        var timing = new ProviderTurnClock(new TestTimeProvider());
        timing.Stop();
        Assert.Null(timing.StartedAt);
        Assert.Null(timing.DurationMilliseconds);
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
                engine.AppendTurn(thread.ThreadId, "sent", "done", selection, workLog: measured);
                Assert.Equal(1234, engine.GetThread(thread.ThreadId)!.Turns[^1].WorkLog!.DurationMilliseconds);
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
