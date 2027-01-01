using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Actual one-key SQLite operations and stored ordinary completed
    // receipts in isolated synthetic database only; no provider or task start.
    internal static void NativeSettledHideAll1626Ownership()
    {
        const string key = SqliteOrchestrationEngine.HideAllSettledToolsSettingKey;
        const string oldSuccess = "client.composer.hideSuccessfulTools";
        const string peerPreference = "client.composer.continueMarkdownLists";
        var at = new DateTimeOffset(2026, 6, 20, 0, 0, 1, TimeSpan.Zero);
        using var temp = new TempInspectorFindDirectory();
        var database = Path.Combine(temp.Root.FullName, "settled-visibility-ownership.sqlite");
        using var db = new SqliteOrchestrationEngine(database);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        using var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        raw.Open();
        db.WriteSetting(oldSuccess, "true");
        db.WriteSetting(peerPreference, "peer-synthetic-literal");
        using (var audit = raw.CreateCommand())
        {
            audit.CommandText = """
                CREATE TABLE test_visibility_writes (n INTEGER);
                CREATE TRIGGER test_visibility_insert AFTER INSERT ON app_settings
                    WHEN NEW.key='client.composer.hideAllSettledTools'
                    BEGIN INSERT INTO test_visibility_writes VALUES(1); END;
                CREATE TRIGGER test_visibility_update AFTER UPDATE ON app_settings
                    WHEN NEW.key='client.composer.hideAllSettledTools'
                    BEGIN INSERT INTO test_visibility_writes VALUES(1); END;
                """;
            audit.ExecuteNonQuery();
        }
        Require(db.TryReadHideAllSettledTools(out var missing) && missing is null &&
            db.TryWriteHideAllSettledTools(null, false, out var defaultRaw) && defaultRaw is null &&
            Writes() == 0 && peer.ReadSetting(key) is null, "absent default OFF read/no-op never creates the setting");
        Require(db.TryWriteHideAllSettledTools(null, true, out var enabled) && enabled == "true" &&
            peer.TryReadHideAllSettledTools(out var peerEnabled) && peerEnabled == "true" && Writes() == 1,
            "first explicit ON commits exactly one key");
        Require(peer.TryWriteHideAllSettledTools(null, true, out var sameDesired) && sameDesired == "true" &&
            Writes() == 1, "peer stale same desired ON is authoritative no-op, not another write");
        Require(peer.TryWriteHideAllSettledTools("true", false, out var disabled) && disabled == "false" &&
            Writes() == 2 && !db.TryWriteHideAllSettledTools("true", true, out var staleOn) && staleOn == "false" &&
            Writes() == 2, "explicit OFF commits once; stale differing desired ON cannot overwrite");
        Require(db.TryWriteHideAllSettledTools("true", false, out var sameOff) && sameOff == "false" &&
            Writes() == 2, "valid same desired OFF is no-op despite stale expected raw");
        foreach (var value in new object[] { "TRUE", " false", "0", "", new string('x', 65536), new byte[] { 116, 114, 117, 101 } })
        {
            ReplacePreference(value);
            var count = Writes();
            Require(!db.TryReadHideAllSettledTools(out _) &&
                !db.TryWriteHideAllSettledTools("false", true, out _) && Writes() == count,
                "noncanonical text/oversize/BLOB is neither absent nor writable authorization");
            Require(RawPreferenceMatches(value), "invalid exact setting bytes/type remain untouched");
        }
        ReplacePreference("false");
        Require(!db.TryWriteHideAllSettledTools("bad", true, out _) && peer.ReadSetting(key) == "false",
            "invalid expected raw cannot grant an explicit write");
        var beforeEnable = Writes();
        Require(db.TryWriteHideAllSettledTools("false", true, out enabled) && enabled == "true" &&
            Writes() == beforeEnable + 1 && peer.ReadSetting(oldSuccess) == "true" &&
            peer.ReadSetting(peerPreference) == "peer-synthetic-literal", "independent key preserves old successful preference and unrelated peer value");

        var project = Guid.NewGuid().ToString("N");
        var checkout = temp.Root.CreateSubdirectory("ordinary-local");
        var location = checkout.FullName;
        Require(db.TryRegisterLocalProject(project, location, out _), "register actual isolated local metadata");
        var configKey = ProjectConfiguration.SettingKey(project);
        var config = new ProjectConfiguration { RemoteHost = "" }.Serialize();
        db.WriteSetting(configKey, config);
        checkout.Delete();
        var initial = db.CreateThread(project, "Fixture", "Actual completed parent", Selection);
        var step = new TurnProgressMessage(0, "step", at.AddSeconds(1).ToString("O"));
        var passed = new TurnActivityItem("passed", ActivityKind.Command, "vp check", "vp check",
            at.AddSeconds(2).ToString("O"), CommandOutput: "ok", Lifecycle: TurnActivityLifecycle.Completed) { CommandExitCode = 0 };
        var failed = passed with { Id = "failed", Timestamp = at.AddSeconds(3).ToString("O"),
            CommandOutput = "synthetic command failure", Lifecycle = TurnActivityLifecycle.Failed, CommandExitCode = 3 };
        var work = new TurnWorkLog(at.ToString("O"), 4000, [step], "final");
        var execution = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: "run-1");
        db.AppendTurn(initial.ThreadId, "user", "step\n\nfinal", Selection, [passed, failed], execution: execution, workLog: work);
        var owner = db.GetThread(initial.ThreadId)!;
        var record = owner.Turns.Single();
        var original = ReadParent();
        var originalWrites = Writes();
        Require(Admitted() && peer.IsOwnedLocalSettledToolVisibility(owner, record) && !Directory.Exists(location) &&
            ReadParent() == original && Writes() == originalWrites,
            "actual current native progress+two LF+final local completed record admits with removed checkout; no reads of a real path or writes");
        Require(AdmitsExact(record with { AssistantMarkdown = "final" }),
            "legacy final-only coherent durable record also admits");
        Require(!AdmitsExact(record with { AssistantMarkdown = "step\r\n\r\nfinal" }) &&
            !AdmitsExact(record with { AssistantMarkdown = "step\nfinal" }) &&
            !AdmitsExact(record with { AssistantMarkdown = "other\n\nfinal" }),
            "raw answer/progress mismatch is refused, never normalized");
        Require(!AdmitsExact(record with { IsInherited = true }) &&
            !AdmitsExact(record with { Notices = [new(TurnNoticeKind.Failed)] }) &&
            !AdmitsExact(record with { Execution = execution with { IsAgentWake = true } }) &&
            !AdmitsExact(record with { Execution = execution with { SenderThreadId = "foreign" } }) &&
            !AdmitsExact(record with { Execution = execution with { CodexAsyncQuestions = [new("thread", "turn", "item", [new("Ask", ["answer"])])] } }) &&
            !AdmitsExact(record with { WorkLog = work with { IsContinuation = true } }) &&
            !AdmitsExact(record with { WorkLog = work with { ProgressMessages = [] } }) &&
            !AdmitsExact(record with { WorkLog = work with { ProgressMessages = [step with { AfterActivityCount = 1 }] } }),
            "interactive, approval-question, delivery, inherited, notice, continuation or missing/shifted progress never hide details");
        foreach (var status in new[] { ThreadStatus.Running, ThreadStatus.Waiting, ThreadStatus.Failed, ThreadStatus.Interrupted, ThreadStatus.Cancelled })
            Require(!AdmitsExact(record with { Execution = execution with { Status = status } }, status),
                "runtime failure, waiting, live, stopped or cancelled durable owner remains visible");
        Require(!AdmitsExact(record with { Activities = [passed with { Kind = ActivityKind.Plan }, failed] }) &&
            !AdmitsExact(record with { Activities = [passed with { Kind = ActivityKind.FileEdit }, failed] }) &&
            !AdmitsExact(record with { Activities = [passed with { Lifecycle = TurnActivityLifecycle.Unknown }, failed] }) &&
            !AdmitsExact(record with { Activities = [passed with { Lifecycle = TurnActivityLifecycle.Running }, failed] }) &&
            !AdmitsExact(record with { Activities = [passed with { CommandExitCode = null }, failed] }) &&
            !AdmitsExact(record with { Activities = [passed with { CommandExitCode = 1 }, failed] }) &&
            !AdmitsExact(record with { Activities = [passed, failed with { CommandExitCode = 0 }] }) &&
            !AdmitsExact(record with { Activities = [passed, failed with { Id = passed.Id }] }) &&
            !AdmitsExact(record with { Activities = [passed with { GeneratedImage = new("synthetic.png", "image/png", "/never-read.png") }, failed] }),
            "noncommand, unknown/incoherent outcomes, duplicate IDs and generated image are not ordinary local terminal commands");
        ReplaceParent(original);
        Require(!db.IsOwnedLocalSettledToolVisibility(owner, record with { AssistantMarkdown = "stale" }) && Admitted(),
            "stale projected record cannot hide even on exact owner");

        foreach (var bad in new[] { "{}", "{", "{\"remoteHost\":\"remote\",\"archived\":false}", "{\"remoteHost\":\"\",\"archived\":true}", "{\"remoteHost\":\"\",\"archived\":false,\"unknown\":1}" })
        {
            db.WriteSetting(configKey, bad);
            Require(!Admitted() && peer.ReadSetting(configKey) == bad, "unknown, remote, invalid or archived durable project refuses");
        }
        db.WriteSetting(configKey, config);
        ReplaceParent(JsonSerializer.Serialize(owner with { DeviceLabel = "foreign" }, LiberCodeJsonContext.Default.ThreadRecord));
        Require(!db.IsOwnedLocalSettledToolVisibility(owner with { DeviceLabel = "foreign" }, record), "foreign owner never admits");
        ReplaceParent(JsonSerializer.Serialize(owner with { LocalSideChatParentId = "side-parent" }, LiberCodeJsonContext.Default.ThreadRecord));
        Require(!db.IsOwnedLocalSettledToolVisibility(owner with { LocalSideChatParentId = "side-parent" }, record), "side-chat owner never admits");
        ReplaceParent(original);
        Require(Admitted(), "exact local ordinary source restored");

        var child = db.CreateThread(project, "Fixture", "Inert completed child", Selection);
        db.WriteDelegatedTask(new DelegatedTaskRecord("fixture-child", owner.ThreadId, child.ThreadId, "Fixture", Selection,
            DelegationIsolation.Shared, null, DelegatedTaskState.Completed, null, at, at, ParentRunId: "run-1",
            WakeParent: false, IsNative: false, StartedAt: at));
        Require(!Admitted() && ReadParent() == original, "durable task receipt prevents hiding ordinary command details, intact source");
        using (var remove = raw.CreateCommand())
        {
            remove.CommandText = "DELETE FROM delegated_tasks WHERE task_id='fixture-child';";
            Require(remove.ExecuteNonQuery() == 1, "remove isolated synthetic task control");
        }
        Require(Admitted(), "exact owner restored after synthetic task removal");
        Require(peer.TryWriteHideAllSettledTools("true", false, out _) && !Admitted(),
            "peer OFF prevents new admission even when earlier local UI had ON");
        Require(peer.TryWriteHideAllSettledTools("false", true, out _) && Admitted(),
            "fresh explicit ON permits a new exact owner observation");
        Require(ReadParent() == original && peer.ReadSetting(oldSuccess) == "true" &&
            peer.ReadSetting(peerPreference) == "peer-synthetic-literal", "exact owner and independent preference source remain unchanged");
        Console.WriteLine("Native settled hide-all 1626 ownership accepted: exact default-off independent CAS/no-ops, bounded stale/type refusals, coherent local settled owner and passive guard receipts with unchanged source.");

        bool Admitted() => db.IsOwnedLocalSettledToolVisibility(owner, record);

        bool AdmitsExact(ChatTurnRecord changed, ThreadStatus status = ThreadStatus.Completed)
        {
            var replacement = owner with { Status = status, Turns = [changed] };
            ReplaceParent(JsonSerializer.Serialize(replacement, LiberCodeJsonContext.Default.ThreadRecord));
            return db.IsOwnedLocalSettledToolVisibility(replacement, changed);
        }

        long Writes()
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT count(*) FROM test_visibility_writes;";
            return (long)command.ExecuteScalar()!;
        }

        void ReplacePreference(object value)
        {
            using var command = raw.CreateCommand();
            command.CommandText = "INSERT INTO app_settings(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            Require(command.ExecuteNonQuery() == 1, "isolated synthetic preference type replacement");
        }

        bool RawPreferenceMatches(object value)
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT value FROM app_settings WHERE key=$key;";
            command.Parameters.AddWithValue("$key", key);
            var current = command.ExecuteScalar();
            return value is byte[] bytes ? current is byte[] actual && bytes.SequenceEqual(actual) : Equals(current, value);
        }

        string ReadParent()
        {
            using var command = raw.CreateCommand();
            command.CommandText = "SELECT payload_json FROM threads WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", owner.ThreadId);
            return (string)command.ExecuteScalar()!;
        }

        void ReplaceParent(string payload)
        {
            using var command = raw.CreateCommand();
            command.CommandText = "UPDATE threads SET payload_json=$payload WHERE thread_id=$id;";
            command.Parameters.AddWithValue("$id", owner.ThreadId);
            command.Parameters.AddWithValue("$payload", payload);
            Require(command.ExecuteNonQuery() == 1, "isolated synthetic actual owner payload replacement");
        }
    }
}
