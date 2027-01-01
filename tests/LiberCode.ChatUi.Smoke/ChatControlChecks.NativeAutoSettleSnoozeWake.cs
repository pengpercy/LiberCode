using System.Globalization;
using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadSettlementService.test.ts:313 (manual). The same executable
    // fixture on the old build actually clears the snooze through its existing
    // generic persistence writer, then fails the exact eventual settlement.
    internal static void NativeAutoSettleSnoozeWakeManual()
    {
        using var fixture = new AutoSettleWakeFixture();
        var owner = fixture.Root("Manual frozen wake");
        var completion = fixture.Anchor(owner);
        var wake = completion.AddDays(4).AddSeconds(-1);
        var scheduledDeadline = wake.AddDays(1);
        fixture.Snooze(owner, scheduledDeadline);
        var snoozed = fixture.State(owner);
        fixture.RefuseSettlement(owner, snoozed, wake, "future snooze precedes explicit manual wake");
        var witness = fixture.ReadWitness(owner, snoozed);
        var generation = fixture.HasTypedWake ? fixture.ReadWakeReceipt(owner) : null;
        if (fixture.HasTypedWake)
        {
            Require(witness is not null, "manual frozen wake has a current durable generation witness");
            Require(fixture.Wake(owner, snoozed, witness, wake) == fixture.Ordinary,
                "actual manual wake clears only the captured snooze");
        }
        else
        {
            // Actual baseline native generic state persistence, not a mocked
            // success signal. The old route lacks a durable wake timestamp.
            fixture.Store.WriteThreadUiStates([new(owner.ThreadId, snoozed with { SnoozedUntil = null })]);
        }
        Require(fixture.State(owner) == fixture.Ordinary, "explicitly woken state is visible to an independent connection");
        if (fixture.HasTypedWake) fixture.AssertWakeReceipt(owner, generation, wake, "manual");
        Console.WriteLine("Native auto-settle manual wake :313 preflight: real completed local root, actual persisted snooze and wake, independent exact state, no provider.");
        fixture.AssertFrozenWindow(owner, wake, "manual");
        Require(fixture.State(owner).SettledAt != scheduledDeadline, "manual wake anchors inactivity at explicit wake, not original deadline");
        Console.WriteLine("Native auto-settle manual wake :313 accepted: exact one-day window restarted at manual wake, durable peer readback and unchanged transcript.");
    }

    // Frozen ThreadSettlementService.test.ts:313 (timer). Use the actual
    // ExpireThreadSnoozes in both builds. Sweep one second after the persisted
    // deadline so receipt must use deadline, never the later sweep clock.
    internal static void NativeAutoSettleSnoozeWakeTimer()
    {
        using var fixture = new AutoSettleWakeFixture();
        var owner = fixture.Root("Timer frozen wake");
        var completion = fixture.Anchor(owner);
        var deadline = completion.AddDays(4).AddSeconds(-1);
        fixture.Snooze(owner, deadline);
        var snoozed = fixture.State(owner);
        var generation = fixture.HasTypedWake ? fixture.ReadWakeReceipt(owner) : null;
        fixture.RefuseSettlement(owner, snoozed, deadline.AddTicks(-1), "future timer deadline prevents settlement");
        Require(fixture.Store.ExpireThreadSnoozes(deadline.AddTicks(-1)) == 0 && fixture.State(owner) == snoozed,
            "timer refuses to clear one tick before its deadline");
        Require(fixture.Store.ExpireThreadSnoozes(deadline.AddSeconds(1)) == 1 && fixture.State(owner) == fixture.Ordinary,
            "actual late timer clears the one elapsed persisted snooze");
        if (fixture.HasTypedWake) fixture.AssertWakeReceipt(owner, generation, deadline, "timer");
        var wokenReceipt = fixture.HasTypedWake ? fixture.ReadWakeReceipt(owner) : null;
        Require(fixture.Peer.ExpireThreadSnoozes(deadline.AddSeconds(2)) == 0 && fixture.State(owner) == fixture.Ordinary,
            "repeated timer sweep does not re-wake the owner");
        if (fixture.HasTypedWake) Require(fixture.ReadWakeReceipt(owner) == wokenReceipt, "duplicate expiry cannot rotate or change exact wake receipt");
        Console.WriteLine("Native auto-settle timer wake :313 preflight: real completed local root, actual late expiry cleared one exact persisted deadline, duplicate failed, no provider.");
        fixture.AssertFrozenWindow(owner, deadline, "timer");
        Require(fixture.State(owner).SettledAt != deadline.AddSeconds(1), "timer wake uses deadline, not sweep time");
        Console.WriteLine("Native auto-settle timer wake :313 accepted: exact one-day window restarted at persisted deadline, late sweep and durable readback.");
    }

    internal static void NativeAutoSettleSnoozeWakeGuards()
    {
        using var fixture = new AutoSettleWakeFixture();
        Require(fixture.HasTypedWake, "new public witness and manual wake APIs exist");

        var aba = fixture.Root("Peer same-deadline ABA");
        var anchor = fixture.Anchor(aba);
        var now = anchor.AddDays(4);
        var deadline = now.AddDays(1);
        fixture.Snooze(aba, deadline);
        var original = fixture.State(aba);
        var stale = fixture.ReadWitness(aba, original) ?? throw new InvalidOperationException("initial snooze witness");
        fixture.Snooze(aba, deadline.AddDays(1), fixture.Peer);
        fixture.Snooze(aba, deadline, fixture.Peer);
        Require(fixture.State(aba) == original, "peer reschedules D1→D2→D1 with same visible state");
        Require(fixture.Wake(aba, original, stale, now) is null && fixture.State(aba) == original,
            "stale wake witness cannot clear peer same-deadline ABA");
        var fresh = fixture.ReadWitness(aba, original) ?? throw new InvalidOperationException("fresh current snooze witness");
        Require(fixture.Wake(aba, original, fresh, now) == fixture.Ordinary, "fresh distinct snooze witness wakes exactly once");
        Require(fixture.Wake(aba, original, fresh, now.AddSeconds(1)) is null && fixture.State(aba) == fixture.Ordinary,
            "duplicate consumed witness cannot rewrite the wake floor");
        fixture.AssertFrozenWindow(aba, now, "fresh peer-generation");

        var twice = fixture.Root("Two actual sequential wakes");
        var firstWake = fixture.Anchor(twice).AddDays(4);
        fixture.TrustedWake(twice, firstWake);
        var secondWake = firstWake.AddHours(12);
        fixture.TrustedWake(twice, secondWake);
        fixture.RefuseSettlement(twice, fixture.Ordinary, firstWake.AddDays(1).AddTicks(1),
            "first wake cannot settle after a second genuine later wake");
        fixture.AssertFrozenWindow(twice, secondWake, "second-genuine-wake");

        var wokenThenUnknownClear = fixture.Root("Known wake then unknown generic clear");
        firstWake = fixture.Anchor(wokenThenUnknownClear).AddDays(4);
        fixture.TrustedWake(wokenThenUnknownClear, firstWake);
        fixture.Snooze(wokenThenUnknownClear, firstWake.AddDays(2));
        fixture.Peer.WriteThreadUiStates([new(wokenThenUnknownClear.ThreadId, fixture.Ordinary)]);
        fixture.RefuseSettlement(wokenThenUnknownClear, fixture.Ordinary, firstWake.AddDays(30),
            "known wake followed by unknown clearance permanently loses eligibility");

        var wokenThenUndo = fixture.Root("Known wake then Undo");
        firstWake = fixture.Anchor(wokenThenUndo).AddDays(4);
        fixture.TrustedWake(wokenThenUndo, firstWake);
        var secondClaim = fixture.Snooze(wokenThenUndo, firstWake.AddDays(2));
        Require(fixture.Peer.UndoSidebarSnooze([secondClaim]).Restored.Count == 1 && fixture.State(wokenThenUndo) == fixture.Ordinary,
            "actual Undo of second snooze restores original ordinary UI state");
        fixture.RefuseSettlement(wokenThenUndo, fixture.Ordinary, firstWake.AddDays(30),
            "known wake cannot survive a subsequent Undo as trusted wake provenance");

        var wokenThenPin = fixture.Root("Known wake then pin ABA");
        firstWake = fixture.Anchor(wokenThenPin).AddDays(4);
        fixture.TrustedWake(wokenThenPin, firstWake);
        fixture.Peer.WriteThreadUiStates([new(wokenThenPin.ThreadId, fixture.Ordinary with { IsPinned = true })]);
        fixture.Peer.WriteThreadUiStates([new(wokenThenPin.ThreadId, fixture.Ordinary)]);
        fixture.RefuseSettlement(wokenThenPin, fixture.Ordinary, firstWake.AddDays(30),
            "known wake followed by pin/unpin ABA cannot bless the owner");

        var staleOwner = fixture.Root("Observed owner changes while snoozed");
        now = fixture.Anchor(staleOwner).AddDays(4);
        fixture.Snooze(staleOwner, now.AddDays(1));
        var staleOwnerState = fixture.State(staleOwner);
        var staleOwnerWitness = fixture.ReadWitness(staleOwner, staleOwnerState) ?? throw new InvalidOperationException("stale owner witness");
        fixture.Peer.AppendTurn(staleOwner.ThreadId, "new synthetic activity", "finished", Selection);
        Require(fixture.Wake(staleOwner, staleOwnerState, staleOwnerWitness, now) is null && fixture.State(staleOwner) == staleOwnerState,
            "stale owner activity cannot clear a currently snoozed peer row");

        var late = fixture.Root("Manual request after deadline");
        deadline = fixture.Anchor(late).AddDays(4);
        fixture.Snooze(late, deadline);
        var lateState = fixture.State(late);
        var lateWitness = fixture.ReadWitness(late, lateState) ?? throw new InvalidOperationException("late manual witness");
        Require(fixture.Wake(late, lateState, lateWitness, deadline) is null && fixture.State(late) == lateState,
            "elapsed deadline cannot be mislabeled as a later manual wake");
        Require(fixture.Peer.ExpireThreadSnoozes(deadline.AddDays(1).AddTicks(1)) >= 1 && fixture.State(late) == fixture.Ordinary,
            "catch-up timer clears elapsed owner after strict inactivity window");
        Require(fixture.Store.TryAutoSettleThread(late, fixture.Ordinary, fixture.EnabledRaw, deadline.AddDays(1).AddTicks(1)) ==
            (fixture.Ordinary with { IsSettled = true, SettledAt = deadline }),
            "late catch-up is immediately eligible at original trustworthy deadline");

        var generic = fixture.Root("Unknown generic clearance");
        now = fixture.Anchor(generic).AddDays(4);
        fixture.Snooze(generic, now.AddDays(1));
        fixture.Peer.WriteThreadUiStates([new(generic.ThreadId, fixture.Ordinary)]);
        fixture.RefuseSettlement(generic, fixture.Ordinary, now.AddDays(30), "unknown generic clear never confers wake provenance");
        var pinned = fixture.Root("Pinned and unpinned while snoozed");
        now = fixture.Anchor(pinned).AddDays(4);
        fixture.Snooze(pinned, now.AddDays(1));
        fixture.Peer.WriteThreadUiStates([new(pinned.ThreadId, fixture.Ordinary with { IsPinned = true })]);
        fixture.Peer.WriteThreadUiStates([new(pinned.ThreadId, fixture.Ordinary)]);
        fixture.RefuseSettlement(pinned, fixture.Ordinary, now.AddDays(30), "pin/clear and manual unpin do not establish wake provenance");
        var manualSettle = fixture.Root("Manually settled and reopened");
        now = fixture.Anchor(manualSettle).AddDays(4);
        fixture.Snooze(manualSettle, now.AddDays(1));
        fixture.Peer.WriteThreadUiStates([new(manualSettle.ThreadId, fixture.Ordinary with { IsSettled = true, SettledAt = now })]);
        fixture.Peer.WriteThreadUiStates([new(manualSettle.ThreadId, fixture.Ordinary)]);
        fixture.RefuseSettlement(manualSettle, fixture.Ordinary, now.AddDays(30), "manual settlement/reopen never confers wake provenance");
        var undo = fixture.Root("Undo restores ordinary state");
        now = fixture.Anchor(undo).AddDays(4);
        var claim = fixture.Snooze(undo, now.AddDays(1));
        var restored = fixture.Peer.UndoSidebarSnooze([claim]);
        Require(restored.Restored.Count == 1 && fixture.State(undo) == fixture.Ordinary, "existing snooze Undo remains usable");
        fixture.RefuseSettlement(undo, fixture.Ordinary, now.AddDays(30), "Undo is not a manual or timer wake");

        var retired = fixture.Root("Retired policy generation");
        now = fixture.Anchor(retired).AddDays(4);
        fixture.Snooze(retired, now.AddDays(1));
        var retiredState = fixture.State(retired);
        var retiredWitness = fixture.ReadWitness(retired, retiredState) ?? throw new InvalidOperationException("retired policy witness");
        fixture.Disable();
        fixture.RefuseSettlement(retired, retiredState, now.AddDays(30), "OFF cannot automatically settle snoozed owner");
        // The ordinary user wake path remains available while OFF. A typed
        // witness from the retired epoch cannot grant auto-settle authority.
        Require(fixture.Wake(retired, retiredState, retiredWitness, now) is null && fixture.State(retired) == retiredState,
            "OFF retires old trusted manual witness without modifying the existing snooze");
        Require(fixture.WakeUnobserved(retired, retiredState, now) == fixture.Ordinary,
            "actual unobserved ordinary wake path clears snooze while OFF");
        Require(fixture.State(retired) == fixture.Ordinary, "ordinary wake remains possible while disabled");
        fixture.RefuseSettlement(retired, fixture.Ordinary, now.AddDays(30), "disabled policy never authorizes settlement");
        fixture.EnableAgain();
        fixture.RefuseSettlement(retired, fixture.Ordinary, now.AddDays(30), "retired wake cannot rearm across explicit off/on");
        var preEnrollment = fixture.PreEnrollment;
        fixture.Snooze(preEnrollment, now.AddDays(1));
        Require(fixture.Store.ExpireThreadSnoozes(now.AddDays(1)) >= 1 && fixture.State(preEnrollment) == fixture.Ordinary,
            "legacy pre-enrollment owner still receives ordinary timer wake");
        fixture.RefuseSettlement(preEnrollment, fixture.Ordinary, now.AddDays(30), "unknown pre-capture history stays ineligible after timer wake");
        using (var missing = new AutoSettleWakeFixture())
        {
            var owner = missing.Root("Marker disappears after trusted wake");
            var wake = missing.Anchor(owner).AddDays(4);
            missing.TrustedWake(owner, wake);
            var originalMarker = missing.Peer.ReadSetting(AutoSettleWakeFixture.WakeMarker) ?? throw new InvalidOperationException("missing fixture marker");
            missing.RemoveWakeMarker();
            missing.RefuseSettlement(owner, missing.Ordinary, wake.AddDays(30), "missing v2 marker cannot authorize prior trusted wake");
            var timerOwner = missing.Root("Elapsed ordinary snooze without marker");
            var due = missing.Anchor(timerOwner).AddDays(4);
            missing.Snooze(timerOwner, due);
            Require(missing.Store.ExpireThreadSnoozes(due) == 1 && missing.State(timerOwner) == missing.Ordinary,
                "without marker ordinary expiry remains functional at exact deadline");
            missing.RefuseSettlement(timerOwner, missing.Ordinary, due.AddDays(30), "markerless timer never confers trusted wake");
            // A missing marker is not evidence that no lifecycle change took
            // place. Simulate actual user-state ABA during the receipt gap and
            // restore the exact old marker only as a synthetic fault control.
            missing.Peer.WriteThreadUiStates([new(owner.ThreadId, missing.Ordinary with { IsPinned = true })]);
            missing.Peer.WriteThreadUiStates([new(owner.ThreadId, missing.Ordinary)]);
            missing.Peer.WriteSetting(AutoSettleWakeFixture.WakeMarker, originalMarker);
            Require(missing.State(owner) == missing.Ordinary, "pin ABA during missing-marker gap restores visible ordinary state");
            missing.RefuseSettlement(owner, missing.Ordinary, wake.AddDays(30), "restoring exact marker cannot rearm trusted wake across hidden lifecycle ABA");
        }
        using (var mismatched = new AutoSettleWakeFixture())
        {
            var owner = mismatched.Root("Mismatched capture after trusted wake");
            var wake = mismatched.Anchor(owner).AddDays(4);
            mismatched.TrustedWake(owner, wake);
            var originalMarker = mismatched.Peer.ReadSetting(AutoSettleWakeFixture.WakeMarker) ?? throw new InvalidOperationException("missing fixture marker");
            mismatched.MismatchWakeMarker();
            mismatched.RefuseSettlement(owner, mismatched.Ordinary, wake.AddDays(30), "v2 marker with different v1 capture cannot authorize wake");
            var timerOwner = mismatched.Root("Elapsed ordinary snooze with mismatched marker");
            var due = mismatched.Anchor(timerOwner).AddDays(4);
            mismatched.Snooze(timerOwner, due);
            Require(mismatched.Store.ExpireThreadSnoozes(due) == 1 && mismatched.State(timerOwner) == mismatched.Ordinary,
                "mismatched marker leaves normal timer expiry available");
            mismatched.RefuseSettlement(timerOwner, mismatched.Ordinary, due.AddDays(30), "mismatched capture cannot grant a new trusted timer wake");
            mismatched.Snooze(owner, wake.AddDays(2));
            mismatched.Peer.WriteThreadUiStates([new(owner.ThreadId, mismatched.Ordinary)]);
            mismatched.Peer.WriteSetting(AutoSettleWakeFixture.WakeMarker, originalMarker);
            Require(mismatched.State(owner) == mismatched.Ordinary, "snooze/clear ABA during mismatched-marker gap restores visible ordinary state");
            mismatched.RefuseSettlement(owner, mismatched.Ordinary, wake.AddDays(30), "restoring exact marker cannot rearm trusted wake across hidden unknown clearance");
        }
        using (var legacy = new AutoSettleWakeFixture())
        {
            legacy.MakeLegacyV1EnabledFixture();
            var owner = legacy.Root("Legacy enabled with no wake schema");
            var due = legacy.Anchor(owner).AddDays(4);
            legacy.Snooze(owner, due);
            Require(legacy.Store.ExpireThreadSnoozes(due) == 1 && legacy.State(owner) == legacy.Ordinary,
                "genuine enabled v1 fixture keeps ordinary expiry route");
            legacy.RefuseSettlement(owner, legacy.Ordinary, due.AddDays(30), "legacy touched history never establishes a wake");
            legacy.ChangeDays(2);
            Require(legacy.Peer.ReadSetting(AutoSettleWakeFixture.WakeMarker) is null && !legacy.HasWakeSchema(),
                "day edit in already-enabled v1 fixture does not silently install v2 observation");
            legacy.RefuseSettlement(owner, legacy.Ordinary, due.AddDays(30), "legacy touched history remains unknown after day edit");
            var untouched = legacy.Root("Existing v1 ordinary inactivity remains functional");
            Require(legacy.Store.TryAutoSettleThread(untouched, legacy.Ordinary, legacy.EnabledRaw, legacy.Anchor(untouched).AddDays(2).AddTicks(1)) is { IsSettled: true },
                "marker-less v1 still supports existing ordinary no-snooze inactivity, without wake upgrade");
        }
        using (var quota = new AutoSettleWakeFixture())
        {
            var owner = quota.Root("Synthetic usage-limit recovery snooze");
            var failedAt = DateTimeOffset.UtcNow;
            var reset = failedAt.AddDays(4);
            // Existing inert local persistence path: deliberately no native
            // session, credential anchor, provider launch or recovery claim.
            quota.Store.AppendTurn(owner.ThreadId, "synthetic quota prompt", "synthetic partial output", Selection,
                execution: new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Failed,
                    UsageLimit: new(ResetAt: reset, ObservedAt: failedAt)));
            var failed = quota.Peer.GetThread(owner.ThreadId) ?? throw new InvalidOperationException("failed fixture owner missing");
            var candidate = UsageLimitRecoveryPolicy.GetCandidate(failed, failedAt)
                ?? throw new InvalidOperationException("actual local usage-limit policy did not recognize synthetic failed turn");
            Require(candidate.Anchor is null && candidate.ResetAt == reset,
                "inert candidate only exposes reset; no provider resume authority");
            Require(quota.Peer.TryMarkUsageLimitSnooze(candidate, failedAt) &&
                quota.State(failed) == (quota.Ordinary with { SnoozedUntil = reset }),
                "real usage-limit recovery API writes its exact own snooze without a provider");
            var recoveryBefore = quota.Store.ReadUsageLimitRecovery(candidate);
            Require(recoveryBefore is { SnoozeConfigured: true, Consumed: false } && recoveryBefore.AutoResume is null,
                "actual usage-limit recovery receipt persists locally and remains unclaimed");
            Require(quota.ReadWitness(failed, quota.State(failed)) is null,
                "usage-limit-owned snooze is not a trusted automatic-inactivity wake generation");
            Require(quota.Store.ExpireThreadSnoozes(reset.AddSeconds(1)) == 1 && quota.State(failed) == quota.Ordinary,
                "ordinary timer still clears elapsed usage-limit snooze without claiming recovery");
            var observation = quota.ReadWakeReceipt(failed);
            Require(observation is null || observation is { State: 2, Wake: null },
                "usage-limit expiry never records a trusted Woken observation");
            Require(quota.Peer.ReadUsageLimitRecovery(candidate) == recoveryBefore,
                "timer expiry leaves usage-limit receipt and no-resume authority unchanged");
            quota.RefuseSettlement(failed, quota.Ordinary, reset.AddDays(30),
                "usage-limit-owned activity remains excluded sufficiently after the ordinary wake");
        }
        Console.WriteLine("Native auto-settle snooze wake guards accepted: exact peer-generation ABA, stale owner, consumed witness, elapsed/manual distinction, late catch-up, generic pin/settle/Undo exclusion, off/re-enroll, repeated genuine wakes, invalid markers, legacy v1 and usage-limit recovery refusal.");
    }

    private sealed class AutoSettleWakeFixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("libercode-auto-settle-wake-");
        private readonly string _db;
        private readonly string _project = Guid.NewGuid().ToString("N");
        internal const string WakeMarker = "desktop.sidebar.auto-settle-snooze-capture.v2";
        private readonly MethodInfo? _readWitness = typeof(SqliteOrchestrationEngine).GetMethod("ReadAutoSettleSnoozeWitness", BindingFlags.Instance | BindingFlags.Public);
        private readonly MethodInfo? _wake = typeof(SqliteOrchestrationEngine).GetMethod("TryWakeAutoSettleSidebarThread", BindingFlags.Instance | BindingFlags.Public);
        private readonly MethodInfo? _wakeUnobserved = typeof(SqliteOrchestrationEngine).GetMethod("TryWakeUnobservedSidebarThread", BindingFlags.Instance | BindingFlags.Public);
        internal SqliteOrchestrationEngine Store { get; }
        internal SqliteOrchestrationEngine Peer { get; }
        internal ThreadUiState Ordinary { get; } = new(false, false, false, null, true, 27, null, null);
        internal ThreadRecord PreEnrollment { get; }
        private AutoSettlePolicy _policy;
        internal string EnabledRaw => _policy.Serialize() ?? throw new InvalidOperationException("missing explicit policy receipt");
        internal bool HasTypedWake => _readWitness is not null && _wake is not null;

        internal AutoSettleWakeFixture()
        {
            _db = Path.Combine(_folder.FullName, "fixture.db");
            Store = new SqliteOrchestrationEngine(_db);
            Peer = SqliteOrchestrationEngine.OpenCurrentSchema(_db);
            var projectPath = Directory.CreateDirectory(Path.Combine(_folder.FullName, "project")).FullName;
            Require(Store.TryRegisterLocalProject(_project, projectPath, out _), "register exact isolated local project");
            PreEnrollment = Root("Legacy pre-opt-in history");
            Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled, "new policy starts disabled");
            Require(AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, off, out _policy) &&
                Store.TryWriteAutoSettlePolicy(null, EnabledRaw), "explicitly enable one-day inactivity policy");
        }

        internal ThreadRecord Root(string title)
        {
            var row = Store.CreateThread(_project, "Fixture", title, Selection);
            Store.AppendTurn(row.ThreadId, "synthetic prompt", "synthetic completed reply", Selection);
            Store.WriteThreadUiStates([new(row.ThreadId, Ordinary)]);
            return Store.GetThread(row.ThreadId) ?? throw new InvalidOperationException("missing fixture owner");
        }

        internal DateTimeOffset Anchor(ThreadRecord owner) => Store.GetEvents(owner.ThreadId)
            .Where(evt => evt.EventType is "thread.created" or "turn.completed")
            .Select(evt => evt.OccurredAt)
            .Append(owner.LastActivityAt ?? throw new InvalidOperationException("missing actual activity"))
            .Max();
        internal ThreadUiState State(ThreadRecord owner) => Peer.ReadThreadUiStates()[owner.ThreadId];
        internal SidebarSnoozeClaim Snooze(ThreadRecord owner, DateTimeOffset deadline, SqliteOrchestrationEngine? writer = null)
        {
            var target = new SidebarSnoozeTarget(owner.ThreadId, owner.ProjectId, owner.Status, owner.LastActivityAt, State(owner));
            var claim = (writer ?? Store).SnoozeSidebarThreads([target], deadline).Single();
            Require(State(owner) == (Ordinary with { SnoozedUntil = deadline }), "exact current ordinary owner is snoozed; rank retained");
            return claim;
        }
        internal object? ReadWitness(ThreadRecord owner, ThreadUiState state) => _readWitness?.Invoke(Store, [owner, state]);
        internal ThreadUiState? Wake(ThreadRecord owner, ThreadUiState state, object? witness, DateTimeOffset now) =>
            _wake?.Invoke(Store, [owner, state, witness, now]) as ThreadUiState;

        internal ThreadUiState? WakeUnobserved(ThreadRecord owner, ThreadUiState state, DateTimeOffset now) =>
            _wakeUnobserved?.Invoke(Store, [owner, state, now]) as ThreadUiState;

        internal sealed record WakeReceipt(string Epoch, int State, string Generation, string? Deadline, string? Wake);
        internal WakeReceipt? ReadWakeReceipt(ThreadRecord owner)
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT epoch,state,generation,pending_deadline,last_wake_utc
                FROM auto_settle_snooze_observation_v2 WHERE thread_id=$id;
                """;
            cmd.Parameters.AddWithValue("$id", owner.ThreadId);
            using var row = cmd.ExecuteReader();
            return row.Read() ? new(row.GetString(0), row.GetInt32(1), row.GetString(2),
                row.IsDBNull(3) ? null : row.GetString(3), row.IsDBNull(4) ? null : row.GetString(4)) : null;
        }
        internal void AssertWakeReceipt(ThreadRecord owner, WakeReceipt? pending, DateTimeOffset wake, string label)
        {
            var receipt = ReadWakeReceipt(owner);
            Require(pending is { State: 0, Deadline: not null } && receipt ==
                (pending with { State = 1, Deadline = null, Wake = wake.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) }),
                label + " exact pending generation atomically becomes one durable Woken receipt at the expected UTC instant");
        }

        internal void TrustedWake(ThreadRecord owner, DateTimeOffset now)
        {
            Snooze(owner, now.AddDays(1));
            var prior = State(owner);
            var currentReceipt = ReadWakeReceipt(owner);
            var witness = ReadWitness(owner, prior) ?? throw new InvalidOperationException("current snooze witness missing");
            Require(Wake(owner, prior, witness, now) == Ordinary && State(owner) == Ordinary,
                "actual typed wake preserves ordinary non-snooze UI fields");
            AssertWakeReceipt(owner, currentReceipt, now, "typed wake");
        }

        internal void RefuseSettlement(ThreadRecord owner, ThreadUiState state, DateTimeOffset now, string reason)
        {
            var prior = State(owner);
            var events = Peer.GetEvents(owner.ThreadId);
            Require(Store.TryAutoSettleThread(owner, state, EnabledRaw, now) is null, reason);
            Require(State(owner) == prior && Peer.GetEvents(owner.ThreadId).SequenceEqual(events), reason + " retains state/events");
        }
        internal void AssertFrozenWindow(ThreadRecord owner, DateTimeOffset wake, string kind)
        {
            Require(State(owner) == Ordinary, kind + " owner awake with exact original non-snooze state");
            var old = Peer.GetEvents(owner.ThreadId).Where(evt => evt.EventType is "thread.created" or "turn.completed").ToArray();
            var oldTurn = Peer.GetThread(owner.ThreadId)?.Turns.Single() ?? throw new InvalidOperationException("fixture turn missing");
            Require(oldTurn.UserMessage == "synthetic prompt" && oldTurn.AssistantMarkdown == "synthetic completed reply",
                kind + " actual completed content exists");
            RefuseSettlement(owner, Ordinary, wake.AddSeconds(1), kind + " frozen prompt time: wake only one second old");
            RefuseSettlement(owner, Ordinary, wake.AddDays(1).AddTicks(-1), kind + " one tick before strict inactivity threshold");
            RefuseSettlement(owner, Ordinary, wake.AddDays(1), kind + " exact inactivity threshold does not settle");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(_db);
            var current = reopened.GetThread(owner.ThreadId) ?? throw new InvalidOperationException("durable owner missing");
            // Equivalent to frozen now + DAY_MS (one day and one second), plus
            // exact native tick-boundary pair above; wake timestamp, not sweep,
            // must anchor the resulting durable settled row.
            var applied = reopened.TryAutoSettleThread(current, Ordinary, EnabledRaw, wake.AddDays(1).AddSeconds(1));
            if (applied is null && !HasTypedWake)
                Console.WriteLine($"Native auto-settle {kind} wake :313 old outcome: real durable wake does not resume automatic inactivity settlement.");
            Require(applied == (Ordinary with { IsSettled = true, SettledAt = wake }) && State(owner) == applied,
                kind + " frozen inactivity resumes after the wake and settles at exact wake timestamp");
            Require(Peer.GetEvents(owner.ThreadId).Where(evt => evt.EventType is "thread.created" or "turn.completed").SequenceEqual(old) &&
                Peer.GetThread(owner.ThreadId)?.Turns.Single().TurnId == oldTurn.TurnId,
                kind + " source events and actual completed turn remain unchanged");
            Require(Peer.GetEvents(owner.ThreadId).Count(evt => evt.EventType == "thread.auto_settled_locally") == 1,
                kind + " exactly one automatic settlement receipt");
            RefuseSettlement(owner, Ordinary, wake.AddDays(2), kind + " repeat sweep cannot claim twice");
        }
        // Deliberate malformed/legacy controls operate only on disposable test
        // databases, never on the product's actual user storage. Normal snooze,
        // wake, settlement and policy edits above use the real public writers.
        private void FixtureSql(string sql)
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _db, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        internal void RemoveWakeMarker() => FixtureSql("DELETE FROM app_settings WHERE key='desktop.sidebar.auto-settle-snooze-capture.v2';");
        internal void MismatchWakeMarker()
        {
            var raw = Peer.ReadSetting(WakeMarker) ?? throw new InvalidOperationException("fixture wake marker missing");
            var fields = raw.Split('|');
            Require(fields.Length == 3, "fixture marker has capture, enrollment and generation");
            fields[0] = DateTimeOffset.ParseExact(fields[0], "O", CultureInfo.InvariantCulture).AddTicks(1).ToString("O", CultureInfo.InvariantCulture);
            Peer.WriteSetting(WakeMarker, string.Join('|', fields));
        }
        internal void MakeLegacyV1EnabledFixture()
        {
            RemoveWakeMarker();
            FixtureSql("""
                DROP TRIGGER auto_settle_snooze_insert_v2;
                DROP TRIGGER auto_settle_snooze_update_v2;
                DROP TRIGGER auto_settle_snooze_delete_v2;
                DROP TRIGGER auto_settle_snooze_thread_delete_v2;
                DROP TABLE auto_settle_snooze_observation_v2;
                """);
            Require(!HasWakeSchema() && Peer.ReadSetting(WakeMarker) is null && Peer.ReadSetting(AutoSettlePolicy.SettingKey) == EnabledRaw,
                "synthetic enabled v1 fixture retains exact earlier policy/capture while v2 schema is absent");
        }
        internal bool HasWakeSchema()
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name='auto_settle_snooze_observation_v2' OR name GLOB 'auto_settle_snooze_*_v2';";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
        }
        internal void ChangeDays(int days)
        {
            var before = EnabledRaw;
            Require(AutoSettlePolicy.TryCreate(days, DateTimeOffset.UtcNow, _policy, out var changed) &&
                Peer.TryWriteAutoSettlePolicy(before, changed.Serialize()!), "existing enabled day edit succeeds without re-enrollment");
            _policy = changed;
        }
        internal void Disable()
        {
            var before = EnabledRaw;
            Require(AutoSettlePolicy.TryCreate(null, DateTimeOffset.UtcNow, _policy, out var disabled) &&
                Peer.TryWriteAutoSettlePolicy(before, disabled.Serialize()!), "explicit peer policy disable succeeds");
            _policy = disabled;
        }
        internal void EnableAgain()
        {
            var before = EnabledRaw;
            Require(AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow, _policy, out var enabled) &&
                Peer.TryWriteAutoSettlePolicy(before, enabled.Serialize()!), "explicit peer policy re-enable succeeds");
            _policy = enabled;
        }
        public void Dispose()
        {
            Peer.Dispose();
            Store.Dispose();
            _folder.Delete(recursive: true);
        }
    }
}
