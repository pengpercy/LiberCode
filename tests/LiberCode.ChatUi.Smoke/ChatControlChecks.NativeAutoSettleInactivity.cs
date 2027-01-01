using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // A local, deterministic SQLite test. No provider or real user's database is
    // opened. Each candidate comes from the actual local registration/thread APIs.
    internal static void NativeAutoSettleInactivity()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-auto-settle-inactivity-");
        try
        {
            var database = Path.Combine(folder.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var projectPath = Directory.CreateDirectory(Path.Combine(folder.FullName, "local-project")).FullName;
            var projectId = Guid.NewGuid().ToString("N");
            var ordinary = new ThreadUiState(false, false, false, null, true, 19, null, null);
            Require(store.TryRegisterLocalProject(projectId, projectPath, out _), "register isolated local project");

            string Stamp(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
            void Execute(string sql, params (string Name, object Value)[] values)
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                foreach (var value in values) command.Parameters.AddWithValue(value.Name, value.Value);
                command.ExecuteNonQuery();
            }
            string? Scalar(string sql, string id)
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.Parameters.AddWithValue("$id", id);
                return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            ThreadRecord Fresh(string id) => store.GetThread(id) ?? throw new InvalidOperationException("synthetic thread missing");
            ThreadUiState? State(string id) => peer.ReadThreadUiStates().GetValueOrDefault(id);
            ThreadRecord Root(string title, ThreadUiState? state = null, string? project = null)
            {
                var created = store.CreateThread(project ?? projectId, "Synthetic project", title, Selection);
                if (state is not null) store.WriteThreadUiStates([new(created.ThreadId, state)]);
                var saved = Fresh(created.ThreadId);
                Require(saved.LastActivityAt is not null, "synthetic persistence preserves real creation activity");
                return saved;
            }
            DateTimeOffset Anchor(ThreadRecord thread) => store.GetEvents(thread.ThreadId)
                .Where(evt => evt.EventType is "thread.created" or "turn.completed")
                .Select(evt => evt.OccurredAt)
                .Append(thread.LastActivityAt ?? throw new InvalidOperationException("missing synthetic activity"))
                .Max();
            DateTimeOffset Due(ThreadRecord thread) => Anchor(thread).AddDays(7).AddTicks(1);
            string ImmutableThread(string id) => Scalar("SELECT payload_json || '|' || updated_at || '|' || title || '|' || is_pinned || '|' || is_settled FROM threads WHERE thread_id=$id", id) ?? "";
            string Events(string id) => Scalar("SELECT group_concat(sequence || ':' || event_type || ':' || occurred_at || ':' || payload_json, '\n') FROM (SELECT * FROM events WHERE thread_id=$id ORDER BY sequence)", id) ?? "";
            void Refused(ThreadRecord expected, ThreadUiState? expectedState, string raw, DateTimeOffset now, string label)
            {
                var state = State(expected.ThreadId);
                var body = ImmutableThread(expected.ThreadId);
                var events = Events(expected.ThreadId);
                Require(store.TryAutoSettleThread(expected, expectedState, raw, now) is null, label + " refuses settlement");
                Require(State(expected.ThreadId) == state && ImmutableThread(expected.ThreadId) == body && Events(expected.ThreadId) == events,
                    label + " retains authoritative state, transcript and events");
            }
            void SettledHistory(string id, IReadOnlyList<OrchestrationEvent> before, DateTimeOffset sweepAt)
            {
                var after = store.GetEvents(id);
                Require(after.Count == before.Count + 2 && after.Take(before.Count).SequenceEqual(before),
                    "settlement retains exact historical events and writes precisely two receipts");
                Require(after[^2].EventType == "thread.auto_settle_lifecycle_touched" && after[^2].PayloadJson == "{}" &&
                    after[^1].EventType == "thread.auto_settled_locally" && after[^1].PayloadJson == "{}" &&
                    after[^1].OccurredAt == sweepAt,
                    "only lifecycle exclusion and single automatic-settle receipt appended");
            }
            static string Raw(AutoSettlePolicy policy) => policy.Serialize() ?? throw new InvalidOperationException("expected explicit policy");
            Require(AutoSettlePolicy.TryRead(null, out var off) && !off.Enabled, "absent policy is disabled");
            var existing = Root("Pre-enrollment local root", ordinary);
            var enrollment = DateTimeOffset.UtcNow;
            Require(enrollment >= Anchor(existing), "fixture enrollment follows existing owner creation");
            Require(AutoSettlePolicy.TryCreate(7, enrollment, off, out var on) && on.Enabled, "explicit fixture enrollment");
            var enabled = Raw(on);
            Refused(existing, ordinary, enabled, Due(existing).AddDays(1), "absent policy");
            store.WriteSetting(AutoSettlePolicy.SettingKey, "malformed");
            Refused(existing, ordinary, "malformed", Due(existing).AddDays(1), "malformed policy");
            Require(!store.TryWriteAutoSettlePolicy("malformed", enabled), "unknown policy cannot authorize a replacement enabled policy");
            // Malformed persisted data is not evidence of an authorized setting.
            // Start the following positive fixture with genuinely absent policy.
            Execute("DELETE FROM app_settings WHERE key=$id;", ("$id", AutoSettlePolicy.SettingKey));
            Require(store.TryWriteAutoSettlePolicy(null, enabled), "first explicit policy enrollment from absent storage");
            Refused(existing, ordinary, enabled, enrollment.AddDays(30), "pre-enrollment local root remains protected");

            var exact = Root("At cutoff", ordinary);
            Refused(exact, ordinary, enabled, Anchor(exact).AddDays(7), "exact activity cutoff");
            Refused(exact, ordinary, enabled, Due(exact).AddTicks(-2), "one tick before activity cutoff");
            var oldWithNewMetadata = Root("Old content, recent metadata", ordinary);
            var now = Due(oldWithNewMetadata);
            Execute("UPDATE threads SET updated_at=$updated WHERE thread_id=$id;", ("$id", oldWithNewMetadata.ThreadId), ("$updated", Stamp(now)));
            oldWithNewMetadata = Fresh(oldWithNewMetadata.ThreadId);
            var priorBody = ImmutableThread(oldWithNewMetadata.ThreadId);
            var priorEvents = store.GetEvents(oldWithNewMetadata.ThreadId);
            var applied = store.TryAutoSettleThread(oldWithNewMetadata, ordinary, enabled, now);
            Require(applied == (ordinary with { IsSettled = true, SettledAt = Anchor(oldWithNewMetadata) }),
                "one tick older actual activity qualifies despite newer metadata");
            Require(State(oldWithNewMetadata.ThreadId) == applied && ImmutableThread(oldWithNewMetadata.ThreadId) == priorBody ,
                "metadata/recent timestamp unchanged; exact recorded activity anchors settle time");
            SettledHistory(oldWithNewMetadata.ThreadId, priorEvents, now);
            Refused(oldWithNewMetadata, ordinary, enabled, now, "duplicate stale sweep");
            Require(State(exact.ThreadId) == ordinary && State(existing.ThreadId) == ordinary, "neighboring rows unaffected");

            var noStateOwner = Root("Default sidebar state");
            Require(State(noStateOwner.ThreadId) is null, "fresh owner has no persisted sidebar state");
            var noStateApplied = store.TryAutoSettleThread(noStateOwner, null, enabled, Due(noStateOwner));
            Require(noStateApplied is { IsSettled: true, IsPinned: false, IsArchived: false, AutoSettleEnabled: true } &&
                noStateApplied.SettledAt == Anchor(noStateOwner) && State(noStateOwner.ThreadId) == noStateApplied,
                "absent default state becomes one ordinary settled row after exact cutoff");

            var staleActivity = Root("Activity raced", ordinary);
            var staleDue = Due(staleActivity);
            peer.AppendTurn(staleActivity.ThreadId, "new user action", "completed response", Selection);
            Refused(staleActivity, ordinary, enabled, staleDue, "peer completed a new turn after observation");
            Refused(Fresh(staleActivity.ThreadId), ordinary, enabled, Anchor(Fresh(staleActivity.ThreadId)).AddDays(7), "fresh actual turn activity");
            var completed = Fresh(staleActivity.ThreadId);
            var completedAnchor = Anchor(completed);
            Require(completedAnchor > Anchor(exact), "latest synthetic turn has a newer durable activity receipt");
            Require(store.TryAutoSettleThread(completed, ordinary, enabled, Due(completed)) ==
                (ordinary with { IsSettled = true, SettledAt = completedAnchor }),
                "completed local turn becomes eligible at its new actual cutoff, not original creation");
            Require(Fresh(completed.ThreadId).Turns.Single().UserMessage == "new user action", "completed turn retained");
            var queueOwner = Root("Queue raced", ordinary);
            var queued = new StoredComposerPrompt(Guid.NewGuid(), queueOwner.ThreadId, "fixture queued followup", Selection, null, null, 1);
            Require(peer.TryQueueComposerPrompt(queued, false), "synthetic peer queue write");
            Refused(queueOwner, ordinary, enabled, Due(queueOwner), "peer queue appeared after observation");
            Require(store.ReadComposerQueue().Single(prompt => prompt.Id == queued.Id).Text == queued.Text, "queue is not consumed or removed");
            var draftOwner = Root("Draft raced", ordinary);
            peer.WriteComposerDraft(draftOwner.ThreadId, "new draft");
            Refused(draftOwner, ordinary, enabled, Due(draftOwner), "peer draft appeared after observation");
            Require(store.ReadComposerDraft(draftOwner.ThreadId) == "new draft", "authored draft preserved");

            foreach (var (label, protectedState) in new (string, ThreadUiState)[]
            {
                ("pinned", ordinary with { IsPinned = true }),
                ("archived", ordinary with { IsArchived = true }),
                ("already settled", ordinary with { IsSettled = true, SettledAt = now.AddDays(-8) }),
                ("per-thread opt-out", ordinary with { AutoSettleEnabled = false }),
                ("future snooze", ordinary with { SnoozedUntil = now.AddDays(1) }),
                ("worktree", ordinary with { WorktreePath = Path.Combine(projectPath, "fixture-worktree") })
            })
            {
                var protectedRow = Root(label, protectedState);
                Refused(protectedRow, State(protectedRow.ThreadId), enabled, Due(protectedRow), label);
            }
            var staleState = Root("State raced", ordinary);
            peer.WriteThreadUiStates([new(staleState.ThreadId, ordinary with { SortIndex = 21 })]);
            Refused(staleState, ordinary, enabled, Due(staleState), "peer sidebar state changed after observation");

            var abaPinned = Root("Pinned then unpinned", ordinary);
            peer.WriteThreadUiStates([new(abaPinned.ThreadId, ordinary with { IsPinned = true })]);
            peer.WriteThreadUiStates([new(abaPinned.ThreadId, ordinary)]);
            Require(State(abaPinned.ThreadId) == ordinary, "pin ABA restored exact visible lifecycle state");
            Refused(abaPinned, ordinary, enabled, Due(abaPinned), "pin/unpin lifecycle provenance");
            var abaSettled = Root("Manual settled then reopened", ordinary);
            peer.WriteThreadUiStates([new(abaSettled.ThreadId, ordinary with { IsSettled = true, SettledAt = now })]);
            peer.WriteThreadUiStates([new(abaSettled.ThreadId, ordinary)]);
            Require(State(abaSettled.ThreadId) == ordinary, "manual reopen restored exact visible lifecycle state");
            Refused(abaSettled, ordinary, enabled, Due(abaSettled), "manual settlement override provenance");
            var abaSnoozed = Root("Snoozed then cleared", ordinary);
            peer.WriteThreadUiStates([new(abaSnoozed.ThreadId, ordinary with { SnoozedUntil = now.AddDays(1) })]);
            peer.WriteThreadUiStates([new(abaSnoozed.ThreadId, ordinary)]);
            Require(State(abaSnoozed.ThreadId) == ordinary, "cleared snooze restored exact visible lifecycle state");
            Refused(abaSnoozed, ordinary, enabled, Due(abaSnoozed).AddDays(2), "snooze wake provenance not known");

            var unknownProject = Root("Unregistered project", ordinary, project: Guid.NewGuid().ToString("N"));
            Refused(unknownProject, ordinary, enabled, Due(unknownProject), "unknown local project ownership");
            var actionOwner = Root("Project configured actions", ordinary);
            var actionConfig = new ProjectConfiguration
            {
                OverridesActions = true,
                Actions = [new ProjectAction("fixture", "Inert fixture action", "fixture-not-a-command", RunOnSettle: true)]
            }.Serialize();
            peer.WriteSetting(ProjectConfiguration.SettingKey(projectId), actionConfig);
            Refused(actionOwner, ordinary, enabled, Due(actionOwner), "settlement action project");
            Require(store.ReadSetting(ProjectConfiguration.SettingKey(projectId)) == actionConfig, "project configuration unchanged");
            Execute("DELETE FROM app_settings WHERE key=$id;", ("$id", ProjectConfiguration.SettingKey(projectId)));

            var inheritedActionOwner = Root("Inherited project action", ordinary);
            peer.WriteSetting(ProjectConfiguration.GlobalActionsKey, actionConfig);
            Refused(inheritedActionOwner, ordinary, enabled, Due(inheritedActionOwner), "inherited global action policy");
            Require(store.ReadSetting(ProjectConfiguration.GlobalActionsKey) == actionConfig, "inherited action setting remains unchanged");
            Execute("DELETE FROM app_settings WHERE key=$id;", ("$id", ProjectConfiguration.GlobalActionsKey));

            var linkedOwner = Root("Linked PR owner", ordinary);
            const string fixturePr = "https://github.com/fixture/repository/pull/7";
            Require(peer.SetLocalPullRequestLink(projectId, linkedOwner.ThreadId, fixturePr, true), "passive fixture PR link persisted locally");
            Refused(linkedOwner, ordinary, enabled, Due(linkedOwner), "linked PR owner");
            Require(store.ReadLocalPullRequestLinkedThreadSummaries(projectId, fixturePr).Threads.Any(row => row.ThreadId == linkedOwner.ThreadId && !row.Settled && !row.Archived),
                "linked PR still reports exact local active owner, without a GitHub request");

            var startupOwner = Root("Outstanding synthetic startup receipt", ordinary);
            var pending = peer.TryReserveProviderStartup(startupOwner.ThreadId, Guid.NewGuid().ToString("N"), new string('A', 64))
                ?? throw new InvalidOperationException("synthetic local startup receipt reservation failed");
            Refused(startupOwner, ordinary, enabled, Due(startupOwner), "outstanding startup receipt");
            Require(store.ReadProviderStartup(startupOwner.ThreadId) == pending, "pending receipt preserved, no provider contacted");
            var writing = peer.TryMarkProviderStartupWrite(pending)
                ?? throw new InvalidOperationException("synthetic startup phase write failed");
            var acknowledged = peer.TryAcknowledgeProviderStartup(writing)
                ?? throw new InvalidOperationException("synthetic startup phase acknowledgment failed");
            Refused(startupOwner, ordinary, enabled, Due(startupOwner), "acknowledged startup receipt still outstanding");
            Require(store.ReadProviderStartup(startupOwner.ThreadId) == acknowledged, "acknowledged receipt preserved");
            var fixtureExecution = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed,
                ApplicationRunId: acknowledged.RunId);
            var fixtureWork = new TurnWorkLog(Stamp(DateTimeOffset.UtcNow), 0, [], "");
            // Only the local persistence API is exercised: an inert synthetic
            // result completes a synthetic receipt; no provider or transport runs.
            var fixtureTurn = peer.AppendProviderStartupTurn(acknowledged, "fixture prompt", "fixture completed", Selection,
                [], [], fixtureExecution, fixtureWork, null);
            Require(store.ReadProviderStartup(startupOwner.ThreadId) is null, "completed synthetic startup receipt retired atomically");
            var afterStartup = Fresh(startupOwner.ThreadId);
            Require(afterStartup.Turns.Single().TurnId == fixtureTurn.TurnId && store.ReadComposerDraft(afterStartup.ThreadId) is null,
                "exact completed local turn retained with no pending receipt or draft");
            Refused(afterStartup, ordinary, enabled, Anchor(afterStartup).AddDays(7), "synthetic startup completion exact activity cutoff");
            Require(store.TryAutoSettleThread(afterStartup, ordinary, enabled, Due(afterStartup)) ==
                (ordinary with { IsSettled = true, SettledAt = Anchor(afterStartup) }),
                "completed synthetic startup owner with no fence is eligible after its latest cutoff");

            var race = Root("Two independent sweeps", ordinary);
            var raceBody = ImmutableThread(race.ThreadId);
            var raceEvents = store.GetEvents(race.ThreadId);
            using var start = new Barrier(2);
            Task<ThreadUiState?> Sweep(SqliteOrchestrationEngine engine) => Task.Run(() =>
            {
                if (!start.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException("synthetic sweep start");
                return engine.TryAutoSettleThread(race, ordinary, enabled, Due(race));
            });
            var outcomes = Task.WhenAll(Sweep(store), Sweep(peer)).GetAwaiter().GetResult();
            var winner = ordinary with { IsSettled = true, SettledAt = Anchor(race) };
            Require(outcomes.Count(state => state == winner) == 1 && outcomes.Count(state => state is null) == 1,
                "two independent SQLite sweeps allow exactly one transition");
            Require(State(race.ThreadId) == winner && ImmutableThread(race.ThreadId) == raceBody ,
                "winner changes only sidebar state; stale sweep cannot alter it");
            SettledHistory(race.ThreadId, raceEvents, Due(race));
            Require(store.ReadSetting(AutoSettlePolicy.SettingKey) == enabled && store.ReadComposerDraft(draftOwner.ThreadId) == "new draft",
                "other owners and global setting unchanged");

            var disableOwner = Root("Before explicit disable", ordinary);
            Require(AutoSettlePolicy.TryCreate(null, DateTimeOffset.UtcNow, on, out var offRevision), "disable existing policy");
            var disabledRaw = Raw(offRevision);
            Require(peer.TryWriteAutoSettlePolicy(enabled, disabledRaw), "peer explicitly disables policy");
            Refused(disableOwner, ordinary, enabled, Due(disableOwner), "stale enabled policy");
            Refused(disableOwner, ordinary, disabledRaw, Due(disableOwner), "current explicit disabled policy");
            var newEnrollment = DateTimeOffset.UtcNow;
            Require(newEnrollment >= Anchor(disableOwner), "re-enrollment follows previous owner creation");
            Require(AutoSettlePolicy.TryCreate(7, newEnrollment, offRevision, out var reenabled), "explicit re-enrollment");
            var reenabledRaw = Raw(reenabled);
            Require(peer.TryWriteAutoSettlePolicy(disabledRaw, reenabledRaw), "peer reenables policy");
            Refused(disableOwner, ordinary, enabled, newEnrollment.AddDays(8), "old enrollment cannot ABA through off/on");
            Refused(disableOwner, ordinary, reenabledRaw, newEnrollment.AddDays(30), "old roots remain protected after re-enrollment");
            var reenrolledRoot = Root("After re-enrollment", ordinary);
            Refused(reenrolledRoot, ordinary, reenabledRaw, Anchor(reenrolledRoot).AddDays(7), "new enrollment requires a full period");
            Require(store.TryAutoSettleThread(reenrolledRoot, ordinary, reenabledRaw, Due(reenrolledRoot)) is { IsSettled: true },
                "new post-enrollment owner settles only after a full period");

            Console.WriteLine("native auto-settle inactivity accepted: opt-in, exact cutoffs, enrollment/re-enrollment, activity vs metadata, stale policy/activity/queue/draft/sidebar, protected rows/PR/actions/startup receipts and two independent SQLite sweeps");
        }
        finally { folder.Delete(recursive: true); }
    }
}
