using System.Globalization;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Supplementary direct SQLite persistence evidence for the exact :650
    // preference toggle; the physical old/final menu fixture establishes red.
    // All owners, projects, and clocks come from isolated inert native fixtures.
    internal static void NativeAutoSettleOptOutCas650()
    {
        using var directory = new TempInspectorFindDirectory();
        var path = Path.Combine(directory.Root.FullName, "optout-cas.db");
        var project = Guid.NewGuid().ToString("N");
        using var store = new SqliteOrchestrationEngine(path);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        Require(store.TryRegisterLocalProject(project, directory.Root.FullName, out _),
            "register isolated exact local metadata owner");
        var normal = new ThreadUiState(false, false, false, null, true, 19, "stable branch", null);
        var implicitDefault = new ThreadUiState(false, false, false, null, true, null, null, null);

        ThreadRecord Root(string title, ThreadUiState? state = null, string? projectId = null)
        {
            var created = store.CreateThread(projectId ?? project, "Inert project", title, Selection);
            store.AppendTurn(created.ThreadId, "Inert prompt.", "Inert answer.", Selection);
            if (state is not null)
                store.WriteThreadUiStates([KeyValuePair.Create(created.ThreadId, state)]);
            return store.GetThread(created.ThreadId)!;
        }

        ThreadUiState? State(string id) => peer.ReadThreadUiStates().GetValueOrDefault(id);
        void PeerState(ThreadRecord owner, ThreadUiState state) =>
            peer.WriteThreadUiStates([KeyValuePair.Create(owner.ThreadId, state)]);

        string? Scalar(string sql, string id)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", id);
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        string? Body(ThreadRecord owner) =>
            Scalar("SELECT payload_json || '|' || updated_at || '|' || title || '|' || is_pinned || '|' || is_settled FROM threads WHERE thread_id=$id;", owner.ThreadId);
        string? Events(ThreadRecord owner) =>
            Scalar("SELECT group_concat(sequence || ':' || event_type || ':' || occurred_at || ':' || payload_json, '\n') FROM (SELECT * FROM events WHERE thread_id=$id ORDER BY sequence);", owner.ThreadId);
        string? DeadlineRaw(ThreadRecord owner) =>
            Scalar("SELECT snoozed_until FROM thread_ui_state WHERE thread_id=$id;", owner.ThreadId);
        bool Same(ThreadUiState? left, ThreadUiState? right) => left == right &&
            (left?.SnoozedUntil is not { } value || right?.SnoozedUntil is { } other && value.EqualsExact(other));
        void Refuse(ThreadRecord owner, ThreadUiState? expected, bool enabled, string label)
        {
            var state = State(owner.ThreadId);
            var body = Body(owner);
            var history = Events(owner);
            var rawDeadline = DeadlineRaw(owner);
            var global = peer.ReadSetting(AutoSettlePolicy.SettingKey);
            Require(!store.TrySetSidebarAutoSettle(owner, expected, enabled, out var rejected) && rejected is null,
                label + " exact preference CAS denied");
            Require(Same(State(owner.ThreadId), state) && Body(owner) == body && Events(owner) == history &&
                DeadlineRaw(owner) == rawDeadline && peer.ReadSetting(AutoSettlePolicy.SettingKey) == global,
                label + " refusal writes no state, history, metadata, or policy");
        }
        void Apply(ThreadRecord owner, ThreadUiState? expected, bool enabled, ThreadUiState desired, string label)
        {
            var body = Body(owner);
            var global = peer.ReadSetting(AutoSettlePolicy.SettingKey);
            Require(store.TrySetSidebarAutoSettle(owner, expected, enabled, out var applied) &&
                Same(applied, desired) && Same(State(owner.ThreadId), desired),
                label + " exact bit-only update and separate peer readback");
            Require(peer.TryReadSidebarAutoSettleState(owner, out var read) && Same(read, desired) &&
                Body(owner) == body && peer.ReadSetting(AutoSettlePolicy.SettingKey) == global,
                label + " exact typed readback, original thread payload and global policy intact");
        }

        // Global OFF/legacy unregistered local project: existing explicit
        // per-owner preference is metadata-only and must keep working.
        var legacy = Root("Previously existing legacy local", normal, "local");
        Require(store.ReadSetting(AutoSettlePolicy.SettingKey) is null &&
            store.TryReadSidebarAutoSettleState(legacy, out var priorLegacy) && Same(priorLegacy, normal),
            "default OFF and existing legacy preference owner admitted");
        var legacyHistory = Events(legacy);
        Apply(legacy, normal, false, normal with { AutoSettleEnabled = false }, "legacy explicit disable");
        Refuse(legacy, normal, false, "legacy stale prior true");
        Apply(legacy, normal with { AutoSettleEnabled = false }, true, normal, "legacy explicit enable");
        Refuse(legacy, normal, true, "same-bit operation is not a write");
        Require(Events(legacy) == legacyHistory && store.ReadSetting(AutoSettlePolicy.SettingKey) is null,
            "legacy explicit preference never starts local automatic policy or settlement history");

        Require(AutoSettlePolicy.TryRead(null, out var off) &&
            AutoSettlePolicy.TryCreate(1, DateTimeOffset.UtcNow.AddDays(-7), off, out var policy) &&
            store.TryWriteAutoSettlePolicy(null, policy.Serialize()!), "enroll explicit local policy");
        var policyRaw = store.ReadSetting(AutoSettlePolicy.SettingKey)!;

        // Exact false/true with a completed owner and no other lifecycle
        // activity. Re-enable does not erase observed opt-out provenance.
        var toggled = Root("Ordinary completed preference owner", normal);
        var oldEvents = store.GetEvents(toggled.ThreadId);
        Apply(toggled, normal, false, normal with { AutoSettleEnabled = false }, "frozen false");
        Refuse(toggled, normal, false, "peer bit already toggled off");
        Apply(toggled, normal with { AutoSettleEnabled = false }, true, normal, "frozen true");
        var after = store.GetEvents(toggled.ThreadId);
        Require(after.Count == oldEvents.Count + 1 && after.Take(oldEvents.Count).SequenceEqual(oldEvents) &&
            after[^1].EventType == "thread.auto_settle_lifecycle_touched" && after[^1].PayloadJson == "{}",
            "ordinary re-enable preserves exactly one durable lifecycle-touched receipt");
        var untouched = Root("Untouched eligible control", normal);
        DateTimeOffset Anchor(ThreadRecord owner) => store.GetEvents(owner.ThreadId)
            .Where(evt => evt.EventType is "thread.created" or "turn.completed")
            .Select(evt => evt.OccurredAt).Append(owner.LastActivityAt!.Value).Max();
        var protectedAt = Anchor(toggled).AddDays(2);
        Require(store.TryAutoSettleThread(toggled, normal, policyRaw, protectedAt) is null &&
            store.GetEvents(toggled.ThreadId).SequenceEqual(after) && Same(State(toggled.ThreadId), normal),
            "explicit false/true does not confer automatic eligibility");
        Require(store.TryAutoSettleThread(untouched, normal, policyRaw, Anchor(untouched).AddDays(2)) ==
            (normal with { IsSettled = true, SettledAt = Anchor(untouched) }),
            "untouched normal owner remains an actual eligible control");

        // Separate peer changes are independent actual typed state writes;
        // each stale CAS must refuse the narrower requested bit update.
        var staleRank = Root("Peer rank", normal);
        PeerState(staleRank, normal with { SortIndex = 71 });
        Refuse(staleRank, normal, false, "stale rank");
        var staleBranch = Root("Peer branch", normal);
        PeerState(staleBranch, normal with { Branch = "peer branch" });
        Refuse(staleBranch, normal, false, "stale branch");
        var staleDeadline = Root("Peer deadline", normal);
        var d = DateTimeOffset.UtcNow.AddHours(2).ToOffset(TimeSpan.FromHours(5.5));
        var snoozed = normal with { SnoozedUntil = d };
        PeerState(staleDeadline, snoozed);
        Refuse(staleDeadline, normal, false, "stale added deadline");
        Refuse(staleDeadline, snoozed with { SnoozedUntil = d.ToUniversalTime() }, false,
            "same deadline instant but nonmatching raw offset");
        var rawDeadline = DeadlineRaw(staleDeadline);
        Apply(staleDeadline, snoozed, false, snoozed with { AutoSettleEnabled = false },
            "fresh exact snoozed preference");
        Require(rawDeadline == DeadlineRaw(staleDeadline), "fresh bit update preserves original offset text");
        Apply(staleDeadline, snoozed with { AutoSettleEnabled = false }, true, snoozed,
            "fresh exact snoozed re-enable");
        Require(rawDeadline == DeadlineRaw(staleDeadline), "re-enable does not clear or restamp prior deadline");

        // Absent UI row is distinct from a peer materialized default row.
        var absent = Root("Exact absent default state");
        Require(State(absent.ThreadId) is null &&
            store.TryReadSidebarAutoSettleState(absent, out var absentState) && absentState is null,
            "validated registered absent row reads true/null");
        Refuse(absent, null, true, "absent implicit true no-op");
        Apply(absent, null, false, implicitDefault with { AutoSettleEnabled = false },
            "validated absent default row materializes exact false");
        Apply(absent, implicitDefault with { AutoSettleEnabled = false }, true, implicitDefault,
            "materialized default row exact re-enable");
        var peerInserted = Root("Peer materializes absent state");
        Require(State(peerInserted.ThreadId) is null, "precondition observed genuinely absent row");
        PeerState(peerInserted, implicitDefault);
        Refuse(peerInserted, null, false, "peer materialized exact default row after absence observation");
        Apply(peerInserted, implicitDefault, false, implicitDefault with { AutoSettleEnabled = false },
            "fresh materialized row explicit preference");

        var deleted = Root("Peer deletes owner", normal);
        peer.DeleteThread(deleted.ThreadId);
        Require(store.GetThread(deleted.ThreadId) is null && State(deleted.ThreadId) is null &&
            !store.TryReadSidebarAutoSettleState(deleted, out var gone) && gone is null,
            "actual peer deletion removes both exact owner and UI state");
        Refuse(deleted, normal, false, "deleted prior row");
        Refuse(deleted, null, false, "deleted owner is not an absent default owner");
        Require(store.GetThread(deleted.ThreadId) is null && State(deleted.ThreadId) is null,
            "stale preference cannot resurrect deleted owner or orphan state");

        var wrongOwner = Root("Mismatched exact owner", normal);
        Require(!store.TryReadSidebarAutoSettleState(wrongOwner with { ProjectId = "not-the-owner" }, out var wrong) &&
            wrong is null, "mismatched project denied");
        Refuse(wrongOwner with { ProjectId = "not-the-owner" }, normal, false, "wrong project owner");

        // Deliberate same-ID simulated peer route changes in this disposable
        // synthetic database. There is no ordinary public route that converts
        // an existing local root into a different device or a side child.
        // Change only the persisted route property, never the expected bit
        // or UI state, to independently prove the in-transaction owner guard.
        void MutateSyntheticRoute(ThreadRecord owner, string field, string value)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE threads SET payload_json=json_set(payload_json,$field,$value) WHERE thread_id=$id AND project_id=$project;";
            command.Parameters.AddWithValue("$field", field);
            command.Parameters.AddWithValue("$value", value);
            command.Parameters.AddWithValue("$id", owner.ThreadId);
            command.Parameters.AddWithValue("$project", owner.ProjectId);
            Require(command.ExecuteNonQuery() == 1 && Same(State(owner.ThreadId), normal),
                "synthetic peer changed only exact durable owner route, same UI state retained");
        }
        var device = Root("Peer device route changed", normal);
        MutateSyntheticRoute(device, "$.deviceLabel", "fixture-other-device-" + Guid.NewGuid().ToString("N"));
        Require(store.GetThread(device.ThreadId) is { } deviceNow &&
            deviceNow.DeviceLabel != device.DeviceLabel &&
            !store.TryReadSidebarAutoSettleState(device, out var staleDevice) && staleDevice is null,
            "same durable ID but changed device refuses exact observed owner");
        Refuse(device, normal, false, "same-ID peer device");

        var lineage = Root("Peer side lineage changed", normal);
        MutateSyntheticRoute(lineage, "$.localSideChatParentId", wrongOwner.ThreadId);
        Require(store.GetThread(lineage.ThreadId)?.LocalSideChatParentId == wrongOwner.ThreadId &&
            !store.TryReadSidebarAutoSettleState(lineage, out var staleLineage) && staleLineage is null,
            "same durable ID but changed side lineage refuses exact observed owner");
        Refuse(lineage, normal, false, "same-ID peer side lineage");

        // Actual project metadata writer (no remote connection/operation);
        // the previously local owner and every sidebar field remain exact.
        var route = Root("Peer project route changed", normal);
        Require(peer.TryWriteProjectConfigurations([(project, new ProjectConfiguration
            { RemoteHost = "unconnected-inert-fixture" })]) &&
            Same(State(route.ThreadId), normal) &&
            !store.TryReadSidebarAutoSettleState(route, out var staleRoute) && staleRoute is null,
            "actual peer project metadata switches to remote, same owner and bit remain untouched");
        Refuse(route, normal, false, "same-ID peer project remote route");
        Require(peer.TryWriteProjectConfigurations([(project, new ProjectConfiguration { Archived = true })]) &&
            Same(State(route.ThreadId), normal) &&
            !store.TryReadSidebarAutoSettleState(route, out var staleArchive) && staleArchive is null,
            "actual peer project metadata archives, same owner and bit remain untouched");
        Refuse(route, normal, false, "same-ID peer project archive");

        Require(peer.ReadSetting(AutoSettlePolicy.SettingKey) == policyRaw &&
            peer.ReadComposerQueue().Count == 0 &&
            !peer.ListThreads().Any(owner => owner.ThreadId == deleted.ThreadId) &&
            peer.GetThread(legacy.ThreadId)?.Turns.Single().UserMessage == "Inert prompt." &&
            peer.GetThread(toggled.ThreadId)?.Turns.Single().AssistantMarkdown == "Inert answer.",
            "policy remains exact, deleted owner absent, existing transcript and queue unchanged");

        Console.WriteLine("Native per-thread auto-settle route guards accepted: same-ID changed durable device, side lineage, peer project remote/archive refused without bit or lifecycle writes.");
        Console.WriteLine("Native per-thread auto-settle direct CAS :650 accepted: exact false/true, off legacy, stale bit/rank/branch/deadline/offset, absent and deleted owners, immutable transcript and global policy, durable lifecycle exclusion.");
    }
}
