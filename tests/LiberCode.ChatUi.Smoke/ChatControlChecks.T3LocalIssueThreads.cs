using System.Collections;
using System.Reflection;
using System.Windows.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3LocalIssueThreads()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-local-issue-");
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.sqlite");
            string Add(SqliteOrchestrationEngine store, string title) =>
                store.CreateThread("project", "Fixture", title, Selection).ThreadId;
            using var writer = new SqliteOrchestrationEngine(database);
            writer.WriteSetting("project.location:project", fixture.FullName);
            var link = typeof(SqliteOrchestrationEngine).GetMethod("SetLocalIssueThreadLink");
            Require(link is not null, "the desktop can explicitly persist an offline issue-to-conversation link");
            void Associate(string id, string tracker = "linear", string host = "linear.app", string scope = "eng", string key = "ENG-7") =>
                link!.Invoke(writer, [id, tracker, host, scope, key, true]);
            var older = Add(writer, "Older");
            var newer = Add(writer, "Newer");
            var settled = Add(writer, "Settled");
            var archived = Add(writer, "Archived");
            var deleted = Add(writer, "Deleted");
            foreach (var id in new[] { older, newer, settled, archived, deleted }) Associate(id);
            Associate(newer, key: "ENG-8");
            Associate(Add(writer, "Wrong number"), key: "ENG-70");
            Associate(Add(writer, "Same number other scope"), scope: "design");
            Associate(Add(writer, "Same number other tracker"), tracker: "github");
            Associate(Add(writer, "Same number other host"), host: "issues.example.invalid");
            var unlinked = Add(writer, "Unlinked");

            var at = new DateTimeOffset(2026, 11, 4, 0, 0, 0, TimeSpan.Zero);
            var state = new ThreadUiState(false, false, false, null, true, null, null, null);
            var archiveStarted = DateTimeOffset.UtcNow.AddSeconds(-1);
            writer.WriteThreadUiStates([
                new(settled, state with { IsSettled = true, SettledAt = at.AddDays(-20) }),
                new(archived, state with { IsArchived = true, SettledAt = at.AddDays(-10) })
            ]);
            writer.DeleteThread(deleted);
            using (var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                raw.Open();
                using var edit = raw.CreateCommand();
                edit.CommandText = """
                    UPDATE threads SET updated_at = $at, payload_json = json_set(payload_json, '$.lastActivityAt', $at)
                    WHERE thread_id = $id;
                    """;
                var time = edit.Parameters.Add("$at", SqliteType.Text);
                var id = edit.Parameters.Add("$id", SqliteType.Text);
                foreach (var (thread, date) in new[] { (older, at.AddDays(-2).AddHours(-1)), (newer, at.AddDays(-2).ToOffset(TimeSpan.FromHours(-11))),
                    (settled, at.AddDays(-1).ToOffset(TimeSpan.FromHours(-8))), (archived, at) })
                {
                    time.Value = date.ToString("O");
                    id.Value = thread;
                    Require(edit.ExecuteNonQuery() == 1, "the fixture retains the exact local activity timestamp");
                }
                using var readArchive = raw.CreateCommand();
                readArchive.CommandText = "SELECT archived_at FROM thread_ui_state WHERE thread_id = $id;";
                readArchive.Parameters.AddWithValue("$id", archived);
                Require(readArchive.ExecuteScalar() is string archivedAt &&
                    DateTimeOffset.TryParse(archivedAt, out var stamped) && stamped.Offset == TimeSpan.Zero && stamped >= archiveStarted,
                    "the local archive action records a new independent UTC timestamp");
                edit.CommandText = "UPDATE thread_ui_state SET archived_at = $at WHERE thread_id = $id;";
                time.Value = at.ToString("O");
                id.Value = archived;
                Require(edit.ExecuteNonQuery() == 1, "the fixture has an archive time independent of its old settled date");
            }

            using var reopened = new SqliteOrchestrationEngine(database);
            var workspace = new MainWindowViewModel(reopened, staticPreview: false);
            var type = typeof(MainWindowViewModel);
            try
            {
                SetField("LocalIssueTracker", "linear");
                SetField("LocalIssueHost", " Linear.app ");
                SetField("LocalIssueScope", "ENG");
                SetField("LocalIssueKey", "ENG-7");
                ((ICommand)type.GetProperty("FindLocalIssueThreadsCommand")!.GetValue(workspace)!).Execute(null);
                var results = ((IEnumerable)type.GetProperty("LocalIssueThreads")!.GetValue(workspace)!).Cast<object>().ToArray();
                Require(results.Select(row => Read<string>(row, "ThreadId")).SequenceEqual([archived, settled, newer, older]),
                    "the reopened local Issue view lists exactly the scoped threads in UTC activity order");
                Require(!Read<bool>(results[0], "Settled") && Read<DateTimeOffset?>(results[0], "ArchivedAt") == at &&
                    Read<bool>(results[1], "Settled") && Read<DateTimeOffset?>(results[1], "ArchivedAt") is null,
                    "the Issue view distinguishes a true archive date from a settled conversation");

                workspace.ActiveThread = reopened.GetThread(unlinked);
                ((ICommand)type.GetProperty("LinkActiveThreadToLocalIssueCommand")!.GetValue(workspace)!).Execute(null);
                Require(Requery().Any(row => Read<string>(row, "ThreadId") == unlinked),
                    "the user's link action saves the current conversation locally");
                ((ICommand)type.GetProperty("UnlinkActiveThreadFromLocalIssueCommand")!.GetValue(workspace)!).Execute(null);
                Require(Requery().Select(row => Read<string>(row, "ThreadId")).SequenceEqual([archived, settled, newer, older]),
                    "unlinking the current conversation leaves all other issue links in place");

                object[] Requery() => ((IEnumerable)type.GetProperty("LocalIssueThreads")!.GetValue(workspace)!).Cast<object>().ToArray();
            }
            finally { type.GetMethod("CloseOrchestration", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(workspace, []); }

            void SetField(string name, string value) => type.GetProperty(name)!.SetValue(workspace, value);
            static T Read<T>(object row, string name) => (T)row.GetType().GetProperty(name)!.GetValue(row)!;
        }
        finally { fixture.Delete(recursive: true); }
    }
}
