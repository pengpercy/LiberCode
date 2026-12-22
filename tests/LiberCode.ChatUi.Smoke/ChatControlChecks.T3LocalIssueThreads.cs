using System.Collections;
using System.Reflection;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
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
            writer.WriteSetting("providers.enableUpdateChecks", "false");
            writer.WriteSetting("providers.configured", "[]");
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
            var parent = writer.GetThread(older)!;
            var side = writer.CreateLocalSideChat(older, "project", "Private side", Selection, parent.RuntimeMode, parent.InteractionMode);
            Require(side is not null, "the fixture owns a real persisted local side chat");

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
                using (var seed = raw.CreateCommand())
                {
                    seed.CommandText = """
                        INSERT INTO local_issue_thread_links(tracker,host_key,scope_key,issue_key,thread_id)
                        VALUES ('linear','linear.app','eng','ENG-7',$side);
                        """;
                    seed.Parameters.AddWithValue("$side", side!.ThreadId);
                    Require(seed.ExecuteNonQuery() == 1, "an exact legacy side-chat association physically exists");
                }
                using var edit = raw.CreateCommand();
                edit.CommandText = """
                    UPDATE threads SET updated_at = $at, payload_json = json_set(payload_json, '$.lastActivityAt', $at)
                    WHERE thread_id = $id;
                    """;
                var time = edit.Parameters.Add("$at", SqliteType.Text);
                var id = edit.Parameters.Add("$id", SqliteType.Text);
                foreach (var (thread, date) in new[] { (older, at.AddDays(-2).AddHours(-1)), (newer, at.AddDays(-2).ToOffset(TimeSpan.FromHours(-11))),
                    (settled, at.AddDays(-1).ToOffset(TimeSpan.FromHours(-8))), (archived, at), (side!.ThreadId, at.AddDays(1)) })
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
                workspace.ActiveThread = reopened.GetThread(older);
                VerifyNativeLinkedIssueSideExclusion(workspace, [archived, settled, newer, older], side!.ThreadId, newer, archived, settled);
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

                Require(!reopened.SetLocalIssueThreadLink(side!.ThreadId, "linear", "linear.app", "eng", "ENG-9", true),
                    "the desktop refuses a new independent issue association for a side chat");
                var fork = reopened.ForkThread(older, "Ordinary fork");
                Require(fork is not null && reopened.SetLocalIssueThreadLink(fork.ThreadId, "linear", "linear.app", "eng", "ENG-9", true) &&
                    reopened.FindLocalIssueThreads("linear", "linear.app", "eng", "ENG-9").Single().ThreadId == fork.ThreadId,
                    "ordinary forks from the parent still support deliberate local associations");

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

    private static void VerifyNativeLinkedIssueSideExclusion(MainWindowViewModel workspace,
        string[] expected, string sideId, string ordinaryId, string archivedId, string settledId)
    {
        workspace.IsRightPanelOpen = true;
        workspace.SelectInspectorTabCommand.Execute("Linked");
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 700, Height = 860, Content = inspector };
        try
        {
            window.Show(); Pump(175);
            var panel = inspector.GetVisualDescendants().OfType<Expander>().Single(expander =>
                expander.IsEffectivelyVisible && expander.Header is "本机 Issue 会话" or "Local Issue Conversations");
            panel.IsExpanded = true;
            Pump(95);
            var inputs = panel.GetVisualDescendants().OfType<TextBox>().Where(field => field.IsEffectivelyVisible).ToArray();
            Require(inputs.Length == 4, "the real tracker, host, scope and issue filters are present");
            var fields = new[] { "linear", " Linear.app ", "ENG", "ENG-7" };
            for (var i = 0; i < inputs.Length; i++)
            {
                Require(inputs[i].Focus(), "an actual local issue filter accepts input");
                inputs[i].SelectAll();
                window.KeyTextInput(fields[i]);
                Pump(30);
            }
            var find = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Content is "查找相关会话" or "Find Related Conversations");
            find.BringIntoView(); Pump(50); Click(window, find);
            var rows = Rows();
            Require(rows.All(button => ((LocalIssueLinkedThread)button.CommandParameter!).ThreadId != sideId),
                "the actual linked-issue browser excludes a historical side chat with an exact stored link");
            Require(rows.Select(button => ((LocalIssueLinkedThread)button.CommandParameter!).ThreadId).SequenceEqual(expected),
                "ordinary related rows retain their exact filter and UTC timestamp order");
            Require(HasLabel(ById(archivedId), "已归档", "Archived") && !HasLabel(ById(archivedId), "已结案", "Settled") &&
                HasLabel(ById(settledId), "已结案", "Settled") && !HasLabel(ById(settledId), "已归档", "Archived"),
                "the actual result labels distinguish archive and settlement");
            var ordinary = ById(ordinaryId);
            ordinary.BringIntoView(); Pump(50); Click(window, ordinary);
            Require(workspace.ActiveThread?.ThreadId == ordinaryId, "clicking the actual related result opens the exact ordinary conversation");

            Button[] Rows() => panel.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.CommandParameter is LocalIssueLinkedThread).ToArray();
            Button ById(string id) => Rows().Single(button => ((LocalIssueLinkedThread)button.CommandParameter!).ThreadId == id);
            static bool HasLabel(Button row, string zh, string en) => row.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && (label.Text == zh || label.Text == en));
        }
        finally { window.Close(); }
    }
}
