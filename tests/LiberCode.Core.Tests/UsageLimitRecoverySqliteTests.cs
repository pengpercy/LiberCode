using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class UsageLimitRecoverySqliteTests
{
    private static readonly DateTimeOffset Failed = new(2026, 12, 6, 13, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Reset = Failed.AddMinutes(10);
    private static readonly ModelSelection Selection = new("instance", ProviderDriverKind.Codex, "model", "high");

    [Fact]
    public async Task ClaimIsAtomicAcrossStoresAndIrrevocableAfterReopen()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "recovery.db");
            UsageLimitRecoveryCandidate candidate;
            using (var first = new SqliteOrchestrationEngine(path))
            using (var second = new SqliteOrchestrationEngine(path))
            {
                candidate = AddFailure(first);
                Assert.False(first.TryClaimUsageLimitRecovery(candidate, Reset.AddTicks(-1), true));
                Assert.False(second.TryClaimUsageLimitRecovery(candidate, Reset, false));
                Assert.True(first.TrySetUsageLimitAutoResume(candidate, true, Failed));
                using var start = new Barrier(2);
                Task<bool> Run(SqliteOrchestrationEngine store) => Task.Factory.StartNew(() =>
                {
                    Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(5)));
                    return store.TryClaimUsageLimitRecovery(candidate, Reset, false);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Assert.Single(await Task.WhenAll(Run(first), Run(second)), won => won);
            }

            using var reopened = new SqliteOrchestrationEngine(path);
            // Offset presentation never changes the key; claim was durable even with no reply recorded.
            Assert.Equal(new(true, Consumed: true), reopened.ReadUsageLimitRecovery(candidate with
            {
                ResetAt = candidate.ResetAt.ToOffset(TimeSpan.FromHours(8))
            }));
            Assert.False(reopened.TrySetUsageLimitAutoResume(candidate, false, Reset));
            Assert.False(reopened.TryClaimUsageLimitRecovery(candidate, Reset, true));
            reopened.DeleteThread(candidate.ThreadId);
            Assert.Equal(new UsageLimitRecoveryState(), reopened.ReadUsageLimitRecovery(candidate));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ExplicitAutoResumeCancelPersistsIndependentlyOfSnooze()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "recovery.db");
            UsageLimitRecoveryCandidate candidate;
            using (var db = new SqliteOrchestrationEngine(path))
            {
                candidate = AddFailure(db);
                Assert.True(db.TrySetUsageLimitAutoResume(candidate, false, Failed));
            }
            using var reopened = new SqliteOrchestrationEngine(path);
            Assert.Equal(new(false), reopened.ReadUsageLimitRecovery(candidate));
            Assert.False(reopened.TryClaimUsageLimitRecovery(candidate, Reset, true));
            Assert.True(reopened.TryMarkUsageLimitSnooze(candidate, Failed));
            Assert.True(reopened.ReadUsageLimitRecovery(candidate).SnoozeConfigured);
            Assert.True(reopened.TryWakeUsageLimitSnooze(candidate, Failed));
            Assert.False(reopened.TryMarkUsageLimitSnooze(candidate, Failed));
            Assert.True(reopened.TryMarkUsageLimitSnooze(candidate, Failed, allowRearm: true));
            Assert.True(reopened.TrySetUsageLimitAutoResume(candidate, true, Failed));
            Assert.True(reopened.TryClaimUsageLimitRecovery(candidate, Reset, false));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ManualSnoozeIsNeverOverwrittenOrClearedByQuota()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "recovery.db"));
            var candidate = AddFailure(db);
            var state = new ThreadUiState(true, false, false, Reset.AddHours(1), false, 9, "branch", "workspace");
            db.WriteThreadUiStates([KeyValuePair.Create(candidate.ThreadId, state)]);
            Assert.False(db.TryMarkUsageLimitSnooze(candidate, Failed));
            Assert.False(db.TryClaimUsageLimitRecovery(candidate, Reset, true));
            Assert.False(db.TryWakeUsageLimitSnooze(candidate, Failed));
            Assert.Equal(state, db.ReadThreadUiStates()[candidate.ThreadId]);

            db.WriteThreadUiStates([KeyValuePair.Create(candidate.ThreadId, state with { SnoozedUntil = null })]);
            Assert.True(db.TryMarkUsageLimitSnooze(candidate, Failed));
            Assert.Equal(state with { SnoozedUntil = Reset }, db.ReadThreadUiStates()[candidate.ThreadId]);
            db.WriteThreadUiStates([KeyValuePair.Create(candidate.ThreadId, state)]);
            Assert.False(db.TryWakeUsageLimitSnooze(candidate, Failed));
            Assert.Equal(state, db.ReadThreadUiStates()[candidate.ThreadId]);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void StaleSelectionSourceEarlierDeadlineAndUnavailableThreadCannotClaim()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "recovery.db"));
            var candidate = AddFailure(db);
            Assert.False(db.TryClaimUsageLimitRecovery(candidate with { ResetAt = Reset.AddMinutes(-1) }, Reset.AddMinutes(-1), true));
            Assert.False(db.TrySetUsageLimitAutoResume(candidate with { SourceTurnId = "older" }, true, Failed));
            db.SwitchModel(candidate.ThreadId, Selection with { ModelId = "different" });
            Assert.False(db.TryClaimUsageLimitRecovery(candidate, Reset, true));
            db.SwitchModel(candidate.ThreadId, Selection);
            var state = new ThreadUiState(false, false, true, null, true, null, null, null);
            db.WriteThreadUiStates([KeyValuePair.Create(candidate.ThreadId, state)]);
            Assert.False(db.TryClaimUsageLimitRecovery(candidate, Reset, true));
            db.WriteThreadUiStates([KeyValuePair.Create(candidate.ThreadId, state with { IsArchived = false, IsSettled = true })]);
            Assert.False(db.TryClaimUsageLimitRecovery(candidate, Reset, true));
            db.WriteThreadUiStates([KeyValuePair.Create(candidate.ThreadId, state with { IsArchived = false })]);
            db.AppendTurn(candidate.ThreadId, "newer", "reply", Selection);
            Assert.False(db.TryClaimUsageLimitRecovery(candidate, Reset, true));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void TrustedDeadlineWithoutNativeAnchorMaySnoozeButNeverResume()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "recovery.db"));
            var candidate = AddFailure(db, native: false);
            Assert.Null(candidate.Anchor);
            Assert.True(db.TryMarkUsageLimitSnooze(candidate, Failed));
            Assert.True(db.TryWakeUsageLimitSnooze(candidate, Failed));
            Assert.False(db.TrySetUsageLimitAutoResume(candidate, true, Failed));
            Assert.False(db.TryClaimUsageLimitRecovery(candidate, Reset, true));
        }
        finally { root.Delete(recursive: true); }
    }

    private static UsageLimitRecoveryCandidate AddFailure(SqliteOrchestrationEngine db, bool native = true)
    {
        var thread = db.CreateThread("project", "project", "quota", Selection, RuntimeMode.ApprovalRequired);
        db.AppendTurn(thread.ThreadId, "prompt", "partial", Selection, execution: new(Selection, null, null,
            SessionId: native ? "native-id" : null, SessionScope: native ? "exact-scope" : null,
            NativeSessionConfirmed: native, Status: ThreadStatus.Failed, UsageLimit: new(Reset, "Asia/Shanghai", Failed),
            UsageLimitAnchor: native ? new("native-id", "exact-scope", Failed, RuntimeMode.ApprovalRequired, InteractionMode.Default, new string('A', 64)) : null));
        return Assert.IsType<UsageLimitRecoveryCandidate>(UsageLimitRecoveryPolicy.GetCandidate(
            Assert.IsType<ThreadRecord>(db.GetThread(thread.ThreadId)), Failed));
    }
}
