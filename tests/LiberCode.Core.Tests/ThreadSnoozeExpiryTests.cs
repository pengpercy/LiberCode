using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ThreadSnoozeExpiryTests
{
    [Fact]
    public void ClearsOnlyElapsedSnoozesWithExactInstantChecksAndIsIdempotentAfterReopening()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-snooze-expiry-");
        try
        {
            var path = Path.Combine(directory.FullName, "workspace.db");
            var now = new DateTimeOffset(2026, 12, 4, 7, 15, 0, TimeSpan.Zero);
            var elapsed = now.ToOffset(TimeSpan.FromHours(8));
            var resnoozed = now.AddTicks(1).ToOffset(TimeSpan.FromHours(-7));
            var state = new ThreadUiState(true, true, true, elapsed, false, 12, "topic", "/fixture/worktree")
                { SettledAt = now.AddDays(-1) };

            string first, second;
            using (var store = new SqliteOrchestrationEngine(path))
            {
                var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
                first = store.CreateThread("p", "Project", "Elapsed", model).ThreadId;
                second = store.CreateThread("p", "Project", "Resnoozed", model).ThreadId;
                store.WriteThreadUiStates([new(first, state), new(second, state)]);
                store.WriteThreadUiStates([new(second, state with { SnoozedUntil = resnoozed })]);
            }
            using (var store = new SqliteOrchestrationEngine(path))
            {
                Assert.Equal(1, store.ExpireThreadSnoozes(now));
                var rows = store.ReadThreadUiStates();
                Assert.Equal(state with { SnoozedUntil = null }, rows[first]);
                Assert.Equal(state with { SnoozedUntil = resnoozed }, rows[second]);
                Assert.Equal(0, store.ExpireThreadSnoozes(now));
            }
            using (var store = new SqliteOrchestrationEngine(path))
            {
                Assert.Null(store.ReadThreadUiStates()[first].SnoozedUntil);
                Assert.Equal(0, store.ExpireThreadSnoozes(now.AddDays(-1)));
                Assert.Equal(1, store.ExpireThreadSnoozes(resnoozed));
                Assert.Equal(0, store.ExpireThreadSnoozes(resnoozed));
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
