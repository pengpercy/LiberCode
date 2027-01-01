using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Isolated synthetic completed receipts; no coordinator, provider, task
    // recovery, checkout reads or real user database.
    internal static void NativeHistoricalChildFold1300Ownership()
    {
        const string run = "run-1";
        var at = new DateTimeOffset(2026, 6, 20, 0, 0, 1, TimeSpan.Zero);
        var project = Guid.NewGuid().ToString("N");
        using var temp = new TempInspectorFindDirectory();
        var database = Path.Combine(temp.Root.FullName, "fold-ownership.sqlite");
        using var db = new SqliteOrchestrationEngine(database);
        var directory = temp.Root.CreateSubdirectory("checkout");
        var location = directory.FullName;
        Require(db.TryRegisterLocalProject(project, location, out _), "isolated exact local registration");
        var configKey = ProjectConfiguration.SettingKey(project);
        var locationKey = "project.location:" + project;
        var config = new ProjectConfiguration { RemoteHost = "" }.Serialize();
        db.WriteSetting(configKey, config);
        var owner = db.CreateThread(project, "Fixture", "Local parent", Selection);
        var command = new TurnActivityItem("item-command", ActivityKind.Command, "vp check", "", at.ToString("O"),
            CommandOutput: "inert", Lifecycle: TurnActivityLifecycle.Completed) { CommandExitCode = 0 };
        var record = db.AppendTurn(owner.ThreadId, "Run checks", "Done", Selection, [command],
            execution: new(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: run),
            workLog: new(at.ToString("O"), 4000, [], "Done"));
        owner = db.GetThread(owner.ThreadId)!;
        var completed = MakeChild("selected-child", run);
        var child = db.GetThread(completed.ChildThreadId!)!;
        var other = MakeChild("other-run-child", "another-run");
        var otherChild = db.GetThread(other.ChildThreadId!)!;
        // The already-saved metadata is sufficient. No checkout access is
        // required by the owner proof even after the empty fixture is removed.
        directory.Delete();
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        raw.Open();
        var parentPayload = ReadPayload("threads", "thread_id", owner.ThreadId);
        var childPayload = ReadPayload("threads", "thread_id", child.ThreadId);
        var otherTaskPayload = ReadPayload("delegated_tasks", "task_id", other.TaskId);
        var selectedTaskPayload = ReadPayload("delegated_tasks", "task_id", completed.TaskId);

        Require(Admitted() && peer.IsOwnedLocalHistoricalAgentFold(owner, record, [completed]) &&
            !Directory.Exists(location) && Intact(), "real exact local selected completed receipt admits despite removed checkout");
        Require(!db.IsOwnedLocalHistoricalAgentFold(owner, record, []) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed, completed]) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed with { ParentRunId = "other" }]) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed with { IsNative = true }]) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed with { WakeParent = true }]) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed with { State = DelegatedTaskState.Running }]) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner with { DeviceLabel = "foreign" }, record, [completed]) &&
            !db.IsOwnedLocalHistoricalAgentFold(owner, record with { AssistantMarkdown = "stale" }, [completed]),
            "incorrect projected owner/turn/card snapshots cannot establish historical fold authority");

        foreach (var bad in new[] { "{", "{}", "{\"remoteHost\":\"other-device\",\"archived\":false}",
            "{\"remoteHost\":\"\",\"archived\":true}", "{\"remoteHost\":\"\",\"archived\":false,\"future\":1}",
            "{\"remoteHost\":\"\",\"remoteHost\":null,\"archived\":false}", new string(' ', 65_537) })
        {
            db.WriteSetting(configKey, bad);
            Require(!Admitted() && peer.ReadSetting(configKey) == bad,
                "missing, malformed, remote, archived, future or ambiguous project scope stays ordinary visible");
        }
        db.WriteSetting(configKey, config);
        db.WriteSetting(locationKey, "//unverified/network");
        Require(!Admitted(), "unverified network registration cannot qualify");
        db.WriteSetting(locationKey, location);
        Require(Admitted(), "restored exact local metadata qualifies without checkout access");

        // Exact parent turn uniqueness and canonical source proof. This
        // mutation is only to a disposable synthetic fixture and is restored.
        ReplacePayload("threads", "thread_id", owner.ThreadId,
            JsonSerializer.Serialize(owner with { Turns = [record, record] }, LiberCodeJsonContext.Default.ThreadRecord));
        Require(!Admitted(), "duplicate durable parent turn/run is ambiguous");
        ReplacePayload("threads", "thread_id", owner.ThreadId, parentPayload);

        // A peer sibling can have a first nonmatching identity and a later
        // duplicate alias to the selected turn/run. The first-key JSON lookup
        // alone would miss it; this must not grant passive fold provenance.
        var sibling = record with { TurnId = "sibling-turn", Execution = record.Execution! with { ApplicationRunId = "sibling-run" } };
        var siblingPayload = JsonSerializer.Serialize(owner with { Turns = [record, sibling] }, LiberCodeJsonContext.Default.ThreadRecord);
        ReplacePayload("threads", "thread_id", owner.ThreadId, siblingPayload);
        Require(Admitted(), "unambiguous other-run sibling metadata does not disqualify selected receipt");
        var selectedTurnId = "\"" + JsonEncodedText.Encode(record.TurnId) + "\"";
        var selectedRunId = "\"" + JsonEncodedText.Encode(run) + "\"";
        foreach (var aliasedSibling in new[]
        {
            siblingPayload.Replace("\"turnId\":\"sibling-turn\"", "\"turnId\":\"sibling-turn\",\"TurnId\":" + selectedTurnId, StringComparison.Ordinal),
            siblingPayload.Replace("\"applicationRunId\":\"sibling-run\"", "\"applicationRunId\":\"sibling-run\",\"ApplicationRunId\":" + selectedRunId, StringComparison.Ordinal),
            siblingPayload.Replace("\"turnId\":\"sibling-turn\"", "\"turnId\":\"sibling-turn\",\"Execution\":{\"applicationRunId\":" + selectedRunId + "}", StringComparison.Ordinal),
            siblingPayload.Replace("\"applicationRunId\":\"sibling-run\"", "\"applicationRunId\":\"sibling-run\",\"applicationRunId\":" + selectedRunId, StringComparison.Ordinal),
            siblingPayload.Replace("\"applicationRunId\":\"sibling-run\"", "\"applicationRunId\":7", StringComparison.Ordinal),
        })
        {
            Require(aliasedSibling != siblingPayload, "exact synthetic sibling metadata mutation exists");
            ReplacePayload("threads", "thread_id", owner.ThreadId, aliasedSibling);
            Require(!Admitted() && ReadPayload("threads", "thread_id", owner.ThreadId) == aliasedSibling,
                "ambiguous or malformed sibling critical identity refuses without rewriting history");
        }
        ReplacePayload("threads", "thread_id", owner.ThreadId, parentPayload);
        Require(Admitted(), "exact parent receipt restored");

        ReplacePayload("threads", "thread_id", child.ThreadId,
            JsonSerializer.Serialize(child with { DeviceLabel = "foreign-machine" }, LiberCodeJsonContext.Default.ThreadRecord));
        Require(!Admitted(), "same child ID cannot hide foreign-device recorded work");
        ReplacePayload("threads", "thread_id", child.ThreadId,
            JsonSerializer.Serialize(child with { LocalSideChatParentId = owner.ThreadId }, LiberCodeJsonContext.Default.ThreadRecord));
        Require(!Admitted(), "same child ID cannot infer a local ordinary side-chat owner");
        ReplacePayload("threads", "thread_id", child.ThreadId, new string(' ', 4 * 1024 * 1024 + 1));
        Require(!Admitted(), "oversized child document is refused before child metadata projection");
        ReplacePayload("threads", "thread_id", child.ThreadId, childPayload);
        db.WriteThreadUiStates([new(child.ThreadId, new ThreadUiState(false, false, false, null, true, null, null, "/fixture-only-worktree"))]);
        Require(!Admitted(), "persisted worktree scope refuses ordinary local historical fold");
        db.WriteThreadUiStates([new(child.ThreadId, new ThreadUiState(false, false, false, null, true, null, null, null))]);
        Require(Admitted(), "exact local child metadata restored");

        // Unrelated run critical classification is inspected, not its
        // narrative contents. A malformed run owner must fail closed.
        using (var cmd = raw.CreateCommand())
        {
            cmd.CommandText = "UPDATE delegated_tasks SET payload_json=json_set(payload_json,'$.ParentRunId',7) WHERE task_id=$id;";
            cmd.Parameters.AddWithValue("$id", other.TaskId);
            Require(cmd.ExecuteNonQuery() == 1, "actual synthetic invalid critical metadata");
        }
        Require(!Admitted(), "an unreadable parent receipt run cannot be silently skipped");
        ReplacePayload("delegated_tasks", "task_id", other.TaskId, otherTaskPayload);
        var another = MakeChild("extra-same-run", run);
        Require(!Admitted() && db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed, another]),
            "partial target run list cannot hide a sibling; exact complete two-card set qualifies");

        // Exact selected task changes while captured card is stale; refusal
        // must not overwrite the current durable task snapshot.
        db.WriteDelegatedTask(completed with { Summary = "New synthetic recorded result" });
        Require(!db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed, another]) &&
            peer.ReadDelegatedTasks().Single(task => task.TaskId == completed.TaskId).Summary == "New synthetic recorded result",
            "stale exact selected task refuses without rewrites");
        ReplacePayload("delegated_tasks", "task_id", completed.TaskId, selectedTaskPayload);
        Require(ReadPayload("threads", "thread_id", owner.ThreadId) == parentPayload &&
            ReadPayload("threads", "thread_id", child.ThreadId) == childPayload &&
            ReadPayload("delegated_tasks", "task_id", other.TaskId) == otherTaskPayload &&
            db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed, another]) &&
            peer.GetThread(otherChild.ThreadId)?.Status == ThreadStatus.Completed &&
            peer.ReadComposerQueue().Count == 0,
            "read-only checks leave exact underlying completed receipts/parent/child records untouched");
        Console.WriteLine("Native historical child fold 1300 ownership accepted: exact saved local parent/run/child receipt, bounded scope metadata, incomplete/ambiguous/stale/malformed/oversize refusals and unchanged durable records.");

        bool Admitted() => db.IsOwnedLocalHistoricalAgentFold(owner, record, [completed]);

        DelegatedTaskRecord MakeChild(string id, string runId)
        {
            var childThread = db.CreateThread(project, "Fixture", id, Selection);
            var childTask = new DelegatedTaskRecord(id, owner.ThreadId, childThread.ThreadId, id, Selection,
                DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, at, at,
                ParentRunId: runId, WakeParent: false, IsNative: false, StartedAt: at);
            db.WriteDelegatedTask(childTask);
            return childTask;
        }

        bool Intact() => ReadPayload("threads", "thread_id", owner.ThreadId) == parentPayload &&
            ReadPayload("threads", "thread_id", child.ThreadId) == childPayload &&
            ReadPayload("delegated_tasks", "task_id", completed.TaskId) == selectedTaskPayload &&
            ReadPayload("delegated_tasks", "task_id", other.TaskId) == otherTaskPayload;

        string ReadPayload(string table, string column, string id)
        {
            using var cmd = raw.CreateCommand();
            cmd.CommandText = $"SELECT payload_json FROM {table} WHERE {column}=$id;";
            cmd.Parameters.AddWithValue("$id", id);
            return (string)cmd.ExecuteScalar()!;
        }

        void ReplacePayload(string table, string column, string id, string payload)
        {
            using var cmd = raw.CreateCommand();
            cmd.CommandText = $"UPDATE {table} SET payload_json=$payload WHERE {column}=$id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$payload", payload);
            Require(cmd.ExecuteNonQuery() == 1, "isolated synthetic fixture payload replacement");
        }
    }
}
