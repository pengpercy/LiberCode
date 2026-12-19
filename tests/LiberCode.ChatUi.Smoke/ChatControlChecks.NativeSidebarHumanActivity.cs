using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarHumanActivity()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-human-sidebar-fixture";
        var temp = Directory.CreateTempSubdirectory("lc-sidebar-human-activity-");
        try
        {
            var database = Path.Combine(temp.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, temp.FullName);
            var agent = Add("A: person at ten, automated update later");
            var human = Add("B: person at ten past");
            var manual = Add("Manual slot");
            var pinned = Add("Pinned slot");
            var legacy = Add("Legacy without a typed turn time");
            Append(agent, "Human starts the conversation.", At(10, 0));
            Append(agent, "Back from a background step", At(10, 30), wake: true);
            Append(human, "Human continues independently.", At(10, 10));
            Append(manual, "Manually placed despite newer activity.", At(12, 0));
            Append(pinned, "Old, explicitly pinned.", At(9, 0));
            store.AppendTurn(legacy.ThreadId, "Older stored history, no authored timestamp.", "Recorded response.", Selection);
            using (var connection = Connect())
            {
                Update(agent, At(10, 30));
                Update(human, At(10, 10));
                Update(manual, At(12, 0));
                Update(pinned, At(9, 0));
                Update(legacy, At(10, 20));
                void Update(ThreadRecord thread, DateTimeOffset time)
                {
                    var current = store.GetThread(thread.ThreadId) ?? throw new InvalidOperationException("missing seeded thread");
                    var projected = current with { LastActivityAt = time };
                    using var command = connection.CreateCommand();
                    command.CommandText = "UPDATE threads SET updated_at = $time, payload_json = $payload WHERE thread_id = $id;";
                    command.Parameters.AddWithValue("$id", thread.ThreadId);
                    command.Parameters.AddWithValue("$time", time.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                    command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(projected, LiberCodeJsonContext.Default.ThreadRecord));
                    Require(command.ExecuteNonQuery() == 1, "one isolated real thread timestamp was seeded");
                }
            }
            store.WriteThreadUiStates([
                new(pinned.ThreadId, new(true, false, false, null, false, 0, null, null)),
                new(manual.ThreadId, new(false, false, false, null, false, 1, null, null)),
            ]);
            var before = Snapshot();
            var rankBefore = store.ReadThreadUiStates();
            Require(store.GetThread(agent.ThreadId) is { Turns.Count: 2 } a &&
                a.LastActivityAt == At(10, 30) &&
                a.Turns[0].Execution is { IsAgentWake: false, UserMessageAt: { } authored } && authored == At(10, 0) &&
                a.Turns[1].Execution is { IsAgentWake: true, UserMessageAt: { } automated } && automated == At(10, 30) &&
                store.GetThread(human.ThreadId) is { Turns.Count: 1 } b && b.LastActivityAt == At(10, 10) &&
                b.Turns[0].Execution?.UserMessageAt == At(10, 10) &&
                store.GetThread(legacy.ThreadId) is { Turns.Count: 1 } c && c.Turns[0].Execution?.UserMessageAt is null,
                "the same readable database contains typed automated and authored markers plus separate untimed legacy history");
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == manual.ThreadId);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 440, Height = 900, Content = sidebar };
            try
            {
                window.Show();
                window.Activate();
                string[] identities = [pinned.ThreadId, manual.ThreadId, agent.ThreadId, human.ThreadId, legacy.ThreadId];
                WaitFor(() => VisualRows().Count == identities.Length &&
                    VisualRows().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(identities),
                    "all five actual local sidebar controls are mounted and no other projected row can replace a fixture");
                var rows = VisualRows();
                Require(rows.Select(row => row.Id).Where(id => id != agent.ThreadId && id != human.ThreadId)
                            .SequenceEqual([pinned.ThreadId, manual.ThreadId, legacy.ThreadId]) &&
                    rows[0].Id == pinned.ThreadId && rows[1].Id == manual.ThreadId && rows[3].Id == legacy.ThreadId &&
                    rows[1].Button.Classes.Contains("selected") && vm.ActiveThread?.ThreadId == manual.ThreadId &&
                    before.SequenceEqual(Snapshot()) && ranksUnchanged(),
                    "the physically positioned pin, manual and legacy rows retain their slots, selection and stored source");
                Console.WriteLine("Native human sidebar preflight: mounted authored and automated rows, exact SQLite times and independent placement guards.");
                Require(rows.Select(row => row.Id).Where(id => id == agent.ThreadId || id == human.ThreadId)
                            .SequenceEqual([human.ThreadId, agent.ThreadId]),
                    "W1187 red: physical Recent order must follow exact human time, not a synthetic wake in the user role");
                Console.WriteLine("Native human sidebar accepted: B ten past precedes A ten despite A's newer wake, unaffected slots and storage unchanged.");

                List<(string Id, Button Button, double Y)> VisualRows() => sidebar.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow && button.Bounds.Height > 0)
                    .Select(button => (Id: ((ThreadRow)button.DataContext!).Thread.ThreadId, Button: button, Y: button.TranslatePoint(default, window)?.Y))
                    .Where(row => row.Y is not null)
                    .Select(row => (row.Id, row.Button, Y: row.Y!.Value))
                    .OrderBy(row => row.Y).ToList();

                bool ranksUnchanged() => store.ReadThreadUiStates() is { } after && after.Count == rankBefore.Count &&
                    rankBefore.All(row => after.TryGetValue(row.Key, out var now) && now == row.Value);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            ThreadRecord Add(string title) => store.CreateThread(project, "Sidebar fixture", title, Selection);
            void Append(ThreadRecord owner, string prompt, DateTimeOffset time, bool wake = false) =>
                store.AppendTurn(owner.ThreadId, prompt, "Recorded response.", Selection,
                    execution: new(Selection, null, null, IsAgentWake: wake, UserMessageAt: time));

            SqliteConnection Connect()
            {
                var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = database, Pooling = false }.ToString());
                connection.Open();
                return connection;
            }

            (string Id, string Updated, string Payload)[] Snapshot()
            {
                using var connection = Connect();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT thread_id, updated_at, payload_json FROM threads ORDER BY thread_id;";
                using var reader = command.ExecuteReader();
                var rows = new List<(string, string, string)>();
                while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                return rows.ToArray();
            }
        }
        finally { temp.Delete(recursive: true); }

        static DateTimeOffset At(int hour, int minute) => new(2026, 3, 9, hour, minute, 0, TimeSpan.Zero);
    }
}
