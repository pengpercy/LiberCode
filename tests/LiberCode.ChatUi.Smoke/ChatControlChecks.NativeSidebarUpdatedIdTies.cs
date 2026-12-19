using Avalonia;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarUpdatedIdTies()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-updated-id-ties-fixture";
        const string older = "2026-03-09T09:00:00.0000000+00:00";
        const string tied = "2026-03-09T10:00:00.0000000+00:00";
        const string latest = "2026-03-09T11:00:00.0000000+00:00";
        var temp = Directory.CreateTempSubdirectory("lc-sidebar-updated-ties-");
        try
        {
            var database = Path.Combine(temp.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, temp.FullName);
            var basis = new InMemoryOrchestrationEngine().CreateThread(project, "Fixture", "Fixture", Selection);
            using (var connection = Connect())
            {
                Add("a", tied);
                Add("z", tied);
                Add("invalid-a", "invalid");
                Add("invalid-z", "invalid");
                Add("newest", latest);
                Add("pinned", older, isPinned: true);
                Add("archived", latest);
                void Add(string id, string timestamp, bool isPinned = false)
                {
                    var thread = basis with
                    {
                        ThreadId = id, Title = id, LastActivityAt = null,
                        IsPinned = isPinned, IsSettled = false,
                    };
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        INSERT INTO threads(thread_id, project_id, title, updated_at, is_pinned, is_settled, payload_json)
                        VALUES($id, $project, $id, $time, $pinned, 0, $payload);
                        """;
                    command.Parameters.AddWithValue("$id", id);
                    command.Parameters.AddWithValue("$project", project);
                    command.Parameters.AddWithValue("$time", timestamp);
                    command.Parameters.AddWithValue("$pinned", isPinned ? 1 : 0);
                    command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord));
                    Require(command.ExecuteNonQuery() == 1, "one exact synthetic SQLite fixture row was inserted");
                }
            }
            store.WriteThreadUiStates([
                KeyValuePair.Create("pinned", new ThreadUiState(true, false, false, null, false, 0, null, null)),
                KeyValuePair.Create("archived", new ThreadUiState(false, false, true, null, false, null, null, null)),
            ]);
            var storedBefore = RawRows();
            var unknownInput = store.ListThreads().Where(thread => thread.LastActivityAt is null)
                .Select(thread => thread.ThreadId).ToArray();
            Require(unknownInput.ToHashSet(StringComparer.Ordinal).SetEquals(["invalid-a", "invalid-z"]),
                "only the two intentionally malformed dates are unknown");
            Require(store.GetThread("a")?.LastActivityAt is { } time && store.GetThread("z")?.LastActivityAt == time &&
                store.GetThread("invalid-a") is { LastActivityAt: null } && store.GetThread("invalid-z") is { LastActivityAt: null },
                "both equal valid dates are read from their real SQLite columns and both malformed dates are accepted as unknown");

            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == "newest");
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 440, Height = 900, Content = sidebar };
            try
            {
                window.Show();
                window.Activate();
                var expectedIds = new[] { "pinned", "newest", "z", "a", "invalid-z", "invalid-a" };
                WaitFor(() => VisualRows().Count == expectedIds.Length &&
                    VisualRows().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(expectedIds),
                    "six actual mounted local buttons preserve the four tie rows, newest and pinned, and omit the archive");
                var clicked = VisualRows().Single(row => row.Id == "newest").Button;
                Require(clicked.Classes.Contains("selected") && vm.ActiveThread?.ThreadId == "newest",
                    "the exact foreground conversation is still selected");
                Console.WriteLine("Native updated sidebar preflight: exact SQLite valid and malformed ties are mounted with pin, newest and no archive.");
                var visible = VisualRows().Select(row => row.Id).ToArray();
                Require(visible.Where(id => id is "newest" or "a" or "z").SequenceEqual(["newest", "z", "a"]),
                    "W1181 red: equal valid times in native unranked local activity need descending IDs");
                Require(visible[0] == "pinned" &&
                    visible.Where(id => id is "invalid-a" or "invalid-z").SequenceEqual(unknownInput) &&
                    storedBefore.SequenceEqual(RawRows()) &&
                    store.ReadThreadUiStates()["pinned"] is { IsPinned: true, SortIndex: 0 } &&
                    store.ReadThreadUiStates()["archived"].IsArchived &&
                    vm.ActiveThread?.ThreadId == "newest" && clicked.Classes.Contains("selected"),
                    "sidebar sorting preserves original SQLite payloads/timestamps, pinned rank, archive and selected identity");
                Console.WriteLine("Native updated sidebar accepted: mounted valid local ties and unchanged unknown order, durable source unchanged.");

                List<(string Id, Button Button, double Y)> VisualRows() => sidebar.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow && button.Bounds.Height > 0)
                    .Select(button => (Id: ((ThreadRow)button.DataContext!).Thread.ThreadId, Button: button, Y: button.TranslatePoint(default, window)?.Y))
                    .Where(row => row.Y is not null)
                    .Select(row => (row.Id, row.Button, Y: row.Y!.Value))
                    .OrderBy(row => row.Y).ToList();
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            SqliteConnection Connect()
            {
                var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
                connection.Open();
                return connection;
            }

            (string Id, string Timestamp, string Json)[] RawRows()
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
    }
}
