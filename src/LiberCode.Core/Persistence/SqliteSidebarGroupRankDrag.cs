using System.Collections.ObjectModel;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    private const int GroupRankShelfLimit = 256;
    private const int GroupRankGlobalLimit = 4096;

    // The entire current Threads collection, including rows outside this
    // active project, in the exact startup order with raw persisted ranks.
    // No payload, title, or conversation body is needed for this witness.
    public sealed record SidebarGroupRankOrderEntry(string ThreadId, int? SortIndex);

    // One exact local rank intent. Its private, nonpooled connection is kept
    // open but holds no transaction while the pointer is dragging. It is
    // used only to compare its own data_version and commit its single move.
    public sealed class SidebarGroupRankDrag : IDisposable
    {
        private SqliteConnection? _connection;
        internal SidebarGroupRankDrag(SqliteOrchestrationEngine owner, SqliteConnection connection,
            string project, string location, string groupWitness, Guid source, SidebarSnoozeTarget[] rows,
            SidebarGroupRankOrderEntry[] globalOrder, Guid foldRevision, SidebarActiveGroupFoldKey[] collapsedGroups,
            GroupRankSnapshot snapshot, long version, string? headingJoinThread)
        {
            Owner = owner; _connection = connection; Project = project; Location = location;
            GroupWitness = groupWitness; Source = source; Rows = rows; GlobalOrder = globalOrder;
            FoldRevision = foldRevision; CollapsedGroups = collapsedGroups; Snapshot = snapshot; Version = version; HeadingJoinThread = headingJoinThread;
        }
        internal SqliteOrchestrationEngine Owner { get; }
        internal string Project { get; }
        internal string Location { get; }
        internal string GroupWitness { get; }
        internal Guid Source { get; }
        internal SidebarSnoozeTarget[] Rows { get; }
        internal SidebarGroupRankOrderEntry[] GlobalOrder { get; }
        internal Guid FoldRevision { get; }
        internal SidebarActiveGroupFoldKey[] CollapsedGroups { get; }
        internal GroupRankSnapshot Snapshot { get; }
        internal long Version { get; }
        internal string? HeadingJoinThread { get; }
        internal SqliteConnection? Take(SqliteOrchestrationEngine owner) => ReferenceEquals(Owner, owner)
            ? Interlocked.Exchange(ref _connection, null) : null;
        public void Dispose() => Interlocked.Exchange(ref _connection, null)?.Dispose();
    }

    internal sealed record GroupRankSnapshot(string Groups, string? Folds, string? Configuration,
        string? ProjectFilter, string? TagFilter, string? HiddenTags);

    public SidebarGroupRankDrag? CaptureSidebarGroupRankDrag(string projectId, string location, SidebarActiveGroupState groupState,
        Guid sourceGroup, IReadOnlyList<SidebarSnoozeTarget> completeActiveRows,
        IReadOnlyList<SidebarGroupRankOrderEntry> globalOrder, Guid foldRevision,
        IReadOnlyList<SidebarActiveGroupFoldKey> collapsedGroups) =>
        CaptureSidebarGroupRankIntent(projectId, location, groupState, sourceGroup, completeActiveRows,
            globalOrder, foldRevision, collapsedGroups, headingJoinThread: null);

    public SidebarGroupRankDrag? CaptureAdjacentSidebarGroupHeadingJoin(string projectId, string location,
        SidebarActiveGroupState groupState, Guid targetGroup, string threadId,
        IReadOnlyList<SidebarSnoozeTarget> completeActiveRows,
        IReadOnlyList<SidebarGroupRankOrderEntry> globalOrder, Guid foldRevision,
        IReadOnlyList<SidebarActiveGroupFoldKey> collapsedGroups) =>
        string.IsNullOrEmpty(threadId) ? null :
        CaptureSidebarGroupRankIntent(projectId, location, groupState, targetGroup, completeActiveRows,
            globalOrder, foldRevision, collapsedGroups, threadId);

    private SidebarGroupRankDrag? CaptureSidebarGroupRankIntent(string projectId, string location,
        SidebarActiveGroupState groupState, Guid sourceGroup, IReadOnlyList<SidebarSnoozeTarget> completeActiveRows,
        IReadOnlyList<SidebarGroupRankOrderEntry> globalOrder, Guid foldRevision,
        IReadOnlyList<SidebarActiveGroupFoldKey> collapsedGroups, string? headingJoinThread)
    {
        if (projectId is "default-workspace" or "libercode-local-scratch" || projectId.Length is 0 or > 256 || projectId.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(location) || groupState is not { Enabled: true } || sourceGroup == Guid.Empty ||
            completeActiveRows.Count is < 2 or > GroupRankShelfLimit ||
            globalOrder.Count is < 2 or > GroupRankGlobalLimit || collapsedGroups.Count > 200 ||
            foldRevision == Guid.Empty && collapsedGroups.Count != 0) return null;
        // Canonicalize the complete caller document before opening the
        // connection, including the exact ordered groups and membership. A
        // same-revision external edit is not the same observed document.
        var groupWitness = SidebarActiveGroupDocument.CanonicalRankWitness(groupState);
        if (groupWitness is null) return null;
        var rows = completeActiveRows.ToArray();
        var order = globalOrder.ToArray();
        var collapsed = collapsedGroups.ToArray();
        if (foldRevision == Guid.Empty && collapsed.Length != 0 || collapsed.Length > 200 || collapsed.Any(key => key is not { ProjectId.Length: > 0 and <= 256 } ||
                key.GroupId == Guid.Empty || key.ProjectId.Any(char.IsControl)) ||
            collapsed.Distinct().Count() != collapsed.Length ||
            !CompleteOrderedRankRows(projectId, rows) || !CompleteGroupRankOrder(rows, order)) return null;
        {
            SqliteConnection? connection = null;
            try
            {
                // Private cache avoids interpreting another pooled/shared
                // handle's version as this receipt's observation. Other
                // writers still share the real SQLite database and WAL.
                var options = new SqliteConnectionStringBuilder(_connectionString)
                { Mode = SqliteOpenMode.ReadWrite, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 1 };
                connection = new SqliteConnection(options.ToString());
                connection.Open();
                var version = GroupRankDataVersion(connection, null);
                GroupRankSnapshot? snapshot;
                using (var tx = connection.BeginTransaction(deferred: true))
                {
                    snapshot = ReadGroupRankSnapshot(connection, tx, projectId, location, groupWitness, sourceGroup,
                        rows, order, foldRevision, collapsed);
                    tx.Commit();
                }
                if (snapshot is null || GroupRankDataVersion(connection, null) != version ||
                    headingJoinThread is not null &&
                        !CanPlanAdjacentHeadingJoin(snapshot, projectId, sourceGroup, headingJoinThread, rows, collapsed))
                    return null;
                var receipt = new SidebarGroupRankDrag(this, connection, projectId, location, groupWitness,
                    sourceGroup, rows, order, foldRevision, collapsed, snapshot, version, headingJoinThread);
                connection = null; // ownership transfers only for a verified receipt
                return receipt;
            }
            catch (Exception error) when (error is SqliteException or InvalidOperationException or IOException) { return null; }
            finally { connection?.Dispose(); }
        }
    }

    public IReadOnlyDictionary<string, int>? TryCommitSidebarGroupRankDrag(SidebarGroupRankDrag receipt, Guid targetGroup) =>
        CommitSidebarGroupRankDrag(receipt, targetGroup);

    // A dedicated Active-shelf marker has a distinct top-bound route, never
    // an implicit empty or missing named-group target on the existing API.
    public IReadOnlyDictionary<string, int>? TryCommitSidebarGroupRankDragAtTop(SidebarGroupRankDrag receipt) =>
        CommitSidebarGroupRankDrag(receipt, null);

    // The immediately preceding non-first ordinary local row is one exact
    // additional rank-only bound. No implicit top, arbitrary slot or membership change.
    public IReadOnlyDictionary<string, int>? TryCommitSidebarGroupRankDragBeforeAdjacentOrdinary(
        SidebarGroupRankDrag receipt, string threadId) =>
        CommitSidebarGroupRankDrag(receipt, null, threadId ?? "");

    private IReadOnlyDictionary<string, int>? CommitSidebarGroupRankDrag(SidebarGroupRankDrag receipt, Guid? targetGroup,
        string? adjacentOrdinary = null)
    {
        if (receipt.Take(this) is not { } connection) return null;
        using (connection)
        {
            if (receipt.HeadingJoinThread is not null || targetGroup == Guid.Empty || targetGroup == receipt.Source ||
                adjacentOrdinary is not null && (targetGroup is not null || string.IsNullOrEmpty(adjacentOrdinary) ||
                    receipt.CollapsedGroups.Contains(new SidebarActiveGroupFoldKey(receipt.Project, receipt.Source)))) return null;
            {
                try
                {
                    using var tx = connection.BeginTransaction(deferred: false);
                    // Same actual connection as capture. Any intervening peer
                    // commit (including byte-for-byte ABA) retires the offer;
                    // do not retry or silently refresh under a stale gesture.
                    if (GroupRankDataVersion(connection, tx) != receipt.Version ||
                        ReadGroupRankSnapshot(connection, tx, receipt.Project, receipt.Location, receipt.GroupWitness,
                            receipt.Source, receipt.Rows, receipt.GlobalOrder, receipt.FoldRevision, receipt.CollapsedGroups) != receipt.Snapshot ||
                        PlanGroupRankMove(receipt.Snapshot, receipt.Project, receipt.Source, targetGroup, receipt.Rows, adjacentOrdinary) is not { Count: > 0 } plan)
                        return null;
                    using var command = connection.CreateCommand();
                    command.Transaction = tx;
                    command.CommandText = """
                        UPDATE thread_ui_state SET sort_index=$next
                        WHERE thread_id=$id AND sort_index=$expected;
                        """;
                    var next = command.Parameters.Add("$next", SqliteType.Integer);
                    var id = command.Parameters.Add("$id", SqliteType.Text);
                    var expected = command.Parameters.Add("$expected", SqliteType.Integer);
                    foreach (var row in receipt.Rows)
                    {
                        if (!plan.TryGetValue(row.ThreadId, out var rank)) continue;
                        id.Value = row.ThreadId; next.Value = rank; expected.Value = row.State!.SortIndex!.Value;
                        if (command.ExecuteNonQuery() != 1) return null;
                    }
                    tx.Commit();
                    return new ReadOnlyDictionary<string, int>(plan);
                }
                catch (Exception error) when (error is SqliteException or InvalidOperationException or IOException) { return null; }
            }
        }
    }

    // The ungrouped row immediately before an expanded named block can
    // become its first member without touching any rank. This uses the same
    // complete read witness and single-use private SQLite receipt as rank
    // moves, but writes only the exact observed group document.
    public bool TryCommitAdjacentSidebarGroupHeadingJoin(SidebarGroupRankDrag receipt, string threadId)
    {
        if (receipt.Take(this) is not { } connection) return false;
        using (connection)
        {
            try
            {
                using var tx = connection.BeginTransaction(deferred: false);
                if (GroupRankDataVersion(connection, tx) != receipt.Version ||
                    ReadGroupRankSnapshot(connection, tx, receipt.Project, receipt.Location, receipt.GroupWitness,
                        receipt.Source, receipt.Rows, receipt.GlobalOrder, receipt.FoldRevision, receipt.CollapsedGroups) != receipt.Snapshot ||
                    receipt.HeadingJoinThread is null || receipt.HeadingJoinThread != threadId ||
                    !CanPlanAdjacentHeadingJoin(receipt.Snapshot, receipt.Project, receipt.Source, threadId,
                        receipt.Rows, receipt.CollapsedGroups) ||
                    !SidebarActiveGroupDocument.TryRead(receipt.Snapshot.Groups, out var document) ||
                    SidebarActiveGroupDocument.Move(receipt.Snapshot.Groups, document.Revision, receipt.Project,
                        threadId, null, null, receipt.Source) is not { } updated)
                    return false;
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE app_settings SET value=$next WHERE key=$key AND value=$expected COLLATE BINARY;";
                cmd.Parameters.AddWithValue("$next", updated);
                cmd.Parameters.AddWithValue("$key", SidebarActiveGroupDocument.Key);
                cmd.Parameters.AddWithValue("$expected", receipt.Snapshot.Groups);
                if (cmd.ExecuteNonQuery() != 1) return false;
                tx.Commit();
                return true;
            }
            catch (Exception error) when (error is SqliteException or InvalidOperationException or IOException) { return false; }
        }
    }

    private static bool CanPlanAdjacentHeadingJoin(GroupRankSnapshot snapshot, string projectId, Guid targetGroup,
        string threadId, SidebarSnoozeTarget[] rows, SidebarActiveGroupFoldKey[] collapsedGroups)
    {
        if (collapsedGroups.Contains(new SidebarActiveGroupFoldKey(projectId, targetGroup)) ||
            !SidebarActiveGroupDocument.TryRead(snapshot.Groups, out var document) ||
            document.Projects.FirstOrDefault(item => item.ProjectId == projectId) is not { } project ||
            Blocks(project, rows) is not { } blocks) return false;
        var target = blocks.FindIndex(block => block.Group == targetGroup);
        return target > 0 && blocks[target - 1].Group is null &&
            blocks[target - 1].Members.SequenceEqual([threadId], StringComparer.Ordinal);
    }

    private static long GroupRankDataVersion(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using var cmd = connection.CreateCommand(); cmd.Transaction = transaction;
        cmd.CommandText = "PRAGMA data_version;";
        return cmd.ExecuteScalar() is long version ? version : throw new InvalidOperationException("SQLite data version unavailable.");
    }

    private static bool CompleteOrderedRankRows(string project, SidebarSnoozeTarget[] rows)
    {
        if (rows.Length is < 2 or > GroupRankShelfLimit) return false;
        long prior = (long)int.MinValue - 1;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is not { ProjectId: { } owner, ThreadId.Length: > 0 and <= 256, Activity: not null,
                    Status: ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or ThreadStatus.Failed or ThreadStatus.Cancelled,
                    State: { IsPinned: false, IsSettled: false, IsArchived: false, SnoozedUntil: null, SettledAt: null,
                             WorktreePath: null, SortIndex: { } rank } } || owner != project ||
                row.ThreadId.Any(char.IsControl) || rank == int.MaxValue || rank <= prior || !seen.Add(row.ThreadId)) return false;
            prior = rank;
        }
        return true;
    }

    private static bool CompleteGroupRankOrder(SidebarSnoozeTarget[] rows, SidebarGroupRankOrderEntry[] order)
    {
        if (order.Length < rows.Length || order.Length > GroupRankGlobalLimit) return false;
        var participantRanks = rows.Select(row => row.State!.SortIndex!.Value).ToHashSet();
        var participantIds = rows.Select(row => row.ThreadId).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long previous = (long)int.MinValue - 1;
        var at = 0;
        foreach (var entry in order)
        {
            if (entry is not { ThreadId.Length: > 0 and <= 256 } || entry.ThreadId.Any(char.IsControl) ||
                !seen.Add(entry.ThreadId) || entry.SortIndex == int.MaxValue) return false;
            var effective = entry.SortIndex ?? int.MaxValue;
            if (effective < previous) return false;
            previous = effective;
            if (participantIds.Contains(entry.ThreadId))
            {
                if (at == rows.Length || rows[at].ThreadId != entry.ThreadId ||
                    rows[at].State!.SortIndex != entry.SortIndex) return false;
                at++;
            }
            else if (participantRanks.Contains(effective)) return false;
        }
        return at == rows.Length;
    }

    private static bool OwnsGroupRankGlobalOrder(SqliteConnection connection, SqliteTransaction tx,
        SidebarGroupRankOrderEntry[] order)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        // LoadWorkspace stably sorts the ListThreads order by effective rank
        // (missing ranks sort as MaxValue). Keep precisely that secondary
        // order, including ties between outsiders, and never read payloads.
        cmd.CommandText = """
            SELECT t.thread_id, u.sort_index, typeof(u.sort_index)
            FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            ORDER BY COALESCE(u.sort_index,2147483647), t.is_pinned DESC, t.updated_at DESC, t.thread_id COLLATE BINARY
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", GroupRankGlobalLimit + 1);
        using var reader = cmd.ExecuteReader();
        foreach (var entry in order)
            if (!reader.Read() || reader.GetString(0) != entry.ThreadId ||
                (entry.SortIndex is { } rank
                    ? reader.IsDBNull(1) || reader.GetString(2) != "integer" || reader.GetInt64(1) != rank
                    : !reader.IsDBNull(1) || reader.GetString(2) != "null")) return false;
        return !reader.Read();
    }

    private static GroupRankSnapshot? ReadGroupRankSnapshot(SqliteConnection connection, SqliteTransaction tx,
        string project, string location, string groupWitness, Guid source, SidebarSnoozeTarget[] rows,
        SidebarGroupRankOrderEntry[] globalOrder, Guid foldRevision, SidebarActiveGroupFoldKey[] collapsedGroups)
    {
        if (!OwnsGroupRankGlobalOrder(connection, tx, globalOrder)) return null;
        var groupRaw = ReadBulkSettleSetting(connection, tx, SidebarActiveGroupDocument.Key);
        var foldRaw = ReadBulkSettleSetting(connection, tx, SidebarActiveGroupFold.Key);
        var config = ReadBulkSettleSetting(connection, tx, ProjectConfiguration.SettingKey(project));
        var filter = ReadBulkSettleSetting(connection, tx, SidebarProjectScope.SettingKey);
        var tag = ReadBulkSettleSetting(connection, tx, "workspace.sidebar.thread-tag");
        var hidden = ReadBulkSettleSetting(connection, tx, "workspace.sidebar.hidden-thread-tags");
        if (ReadBulkSettleSetting(connection, tx, "project.location:" + project) != location ||
            !string.IsNullOrEmpty(filter) && filter != project || !string.IsNullOrEmpty(tag) || !string.IsNullOrEmpty(hidden) ||
            config is { Length: > 65536 } || ProjectConfiguration.Read(config) is { Archived: true } or { RemoteHost.Length: > 0 } ||
            !string.IsNullOrEmpty(config) && ProjectConfiguration.Read(config).Serialize() != config ||
            groupRaw is null || !SidebarActiveGroupDocument.TryRead(groupRaw, out var groups) || !groups.Enabled ||
            SidebarActiveGroupDocument.CanonicalRankWitness(groups) != groupWitness ||
            groups.Projects.FirstOrDefault(value => value.ProjectId == project) is not { } owned ||
            !owned.Groups.Any(group => group.Id == source) || !SidebarActiveGroupFold.TryRead(foldRaw, out var folds) ||
            folds.Revision != foldRevision || !folds.Collapsed.SequenceEqual(collapsedGroups) ||
            folds.Collapsed.Any(key => key.ProjectId == project && !owned.Groups.Any(group => group.Id == key.GroupId)))
            return null;

        // A folded group is only a presentation choice. Its complete logical
        // shelf and every member rank still have to match the live DB below.
        // Neither this document nor any group membership is written.

        // DB verifies that the caller did not omit any live unpinned/active
        // row. Running, snoozed, delegated, imported or malformed candidates
        // are conservatively refused instead of being hidden by a filter.
        using var cmd = connection.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT t.thread_id, u.sort_index,
                   json_extract(t.payload_json,'$.forkedFrom') IS NULL AND
                     COALESCE(json_extract(t.payload_json,'$.isBorrowedWorktree'),0)=0,
                   EXISTS (SELECT 1 FROM composer_queue q WHERE q.thread_id=t.thread_id)
            FROM threads t LEFT JOIN thread_ui_state u ON u.thread_id=t.thread_id
            WHERE t.project_id=$project AND COALESCE(u.is_pinned,t.is_pinned)=0 AND
                COALESCE(u.is_settled,t.is_settled)=0 AND COALESCE(u.is_archived,0)=0
            ORDER BY u.sort_index, t.thread_id COLLATE BINARY LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$project", project);
        cmd.Parameters.AddWithValue("$limit", GroupRankShelfLimit + 1);
        using (var reader = cmd.ExecuteReader())
        {
            foreach (var row in rows)
                if (!reader.Read() || reader.GetString(0) != row.ThreadId || reader.IsDBNull(1) ||
                    reader.GetInt64(1) != row.State!.SortIndex || !reader.GetBoolean(2) || reader.GetBoolean(3)) return null;
            if (reader.Read()) return null;
        }
        foreach (var row in rows)
            if (!OwnsSnoozeTarget(cmd, row, null, out _)) return null; // shared exact read-only passive-row predicate
        var ids = rows.Select(row => row.ThreadId).ToHashSet(StringComparer.Ordinal);
        if (owned.Members.Any(member => !ids.Contains(member.ThreadId)) || Blocks(owned, rows) is null) return null;
        return new(groupRaw, foldRaw, config, filter, tag, hidden);
    }

    private sealed record RankedBlock(Guid? Group, string[] Members);

    private static List<RankedBlock>? Blocks(SidebarActiveGroupProject project, SidebarSnoozeTarget[] rows)
    {
        var groups = project.Members.ToDictionary(member => member.ThreadId, member => member.GroupId, StringComparer.Ordinal);
        var seen = new HashSet<Guid>();
        var result = new List<RankedBlock>();
        for (var index = 0; index < rows.Length;)
        {
            if (!groups.TryGetValue(rows[index].ThreadId, out var group))
            { result.Add(new(null, [rows[index++].ThreadId])); continue; }
            if (!seen.Add(group)) return null; // projected group cannot hide a noncontiguous raw sequence
            var members = new List<string>();
            do { members.Add(rows[index++].ThreadId); }
            while (index < rows.Length && groups.TryGetValue(rows[index].ThreadId, out var next) && next == group);
            result.Add(new(group, members.ToArray()));
        }
        return result;
    }

    private static Dictionary<string, int>? PlanGroupRankMove(GroupRankSnapshot snapshot, string project, Guid source,
        Guid? target, SidebarSnoozeTarget[] rows, string? adjacentOrdinary = null)
    {
        if (!SidebarActiveGroupDocument.TryRead(snapshot.Groups, out var document) ||
            document.Projects.FirstOrDefault(value => value.ProjectId == project) is not { } groupProject ||
            Blocks(groupProject, rows) is not { } units) return null;
        var from = units.FindIndex(unit => unit.Group == source);
        var to = adjacentOrdinary is not null
            ? units.FindIndex(unit => unit.Group is null && unit.Members.SequenceEqual([adjacentOrdinary], StringComparer.Ordinal))
            : target is { } group ? units.FindIndex(unit => unit.Group == group) : 0;
        if (from < 0 || to < 0 || from == to ||
            adjacentOrdinary is not null && (to == 0 || to != from - 1)) return null;
        var block = units[from];
        units.RemoveAt(from);
        // Same direction as T3 header-to-header: downward after the complete
        // target, upward before it, never inside it. Integer native ranks
        // are dense; permute only existing slots along the affected interval.
        units.Insert(to, block);
        var ordered = units.SelectMany(unit => unit.Members).ToArray();
        if (ordered.Length != rows.Length) return null;
        var changes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Length; i++)
            if (ordered[i] != rows[i].ThreadId) changes.Add(ordered[i], rows[i].State!.SortIndex!.Value);
        return changes;
    }
}
