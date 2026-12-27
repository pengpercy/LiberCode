using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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
    internal static void NativePaletteAffinityFrozenRank()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string savedKey = "palette.thread-picks.v1";
        const string project = "palette-rank-frozen-fixture";
        const string epilogue = "Goldbug epilogue", processes = "Goldbug processes", notes = "Goldbug notes";
        const string queryText = "goldbug";
        // Frozen paletteSearch.test.ts:104; both cases use identical title match quality.
        var fixedNow = new DateTimeOffset(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
        var query = new ThreadSearchQuery(queryText);
        Require(new[] { epilogue, processes, notes }.All(title => query.ScorePaletteTerm(title) == 14),
            "the three frozen titles exercise the same strong whole-word match tier");
        var open = new PaletteThreadPick("notes", "UNRELATED", fixedNow.AddDays(-1)) { Score = 12 };
        Require(open.HasOpenScore(fixedNow) && !open.Query.StartsWith(query.PalettePickKey, StringComparison.Ordinal),
            "the frozen open score is eligible without an exact or prefix query pick");
        Require(Direct(fixedNow, [(epilogue, -20, null), (processes, -1, null)]).SequenceEqual([processes, epilogue]) &&
            Direct(fixedNow, [(processes, -1, null), (notes, -40, open)]).SequenceEqual([notes, processes]),
            "actual Core title affinity ranks the exact frozen recent-activity and frequent-open title arrays");
        Console.WriteLine("Palette frozen affinity direct: exact 2026-10-23 vectors, equal strong title tier, no query-pick promotion.");

        var scratch = Directory.CreateTempSubdirectory("lc-palette-frozen-affinity-");
        try
        {
            // The UI uses its real UTC clock. Use the same relative days with a
            // single fresh anchor per scenario; these are wide score margins, not a clock race.
            Mounted("activity", epilogue, -20, processes, -1, null, [processes, epilogue]);
            Mounted("open-score", processes, -1, notes, -40, notes, [notes, processes]);
            Console.WriteLine("Native palette frozen affinity accepted: both exact ordered title arrays through real mounted local palette and unchanged SQLite.");
        }
        finally { scratch.Delete(recursive: true); }

        string[] Direct(DateTimeOffset now, (string Title, int Days, PaletteThreadPick? Open)[] rows)
        {
            var scores = rows.Select(item =>
                (item.Title, Score: query.ScorePaletteTitle(item.Title, now.AddDays(item.Days), now, item.Open))).ToArray();
            Require(scores.All(item => item.Score is not null), "all frozen strong title affinity scores are available");
            return scores.OrderByDescending(item => item.Score).Select(item => item.Title).ToArray();
        }

        void Mounted(string name, string firstTitle, int firstDays, string secondTitle, int secondDays,
            string? openTitle, string[] expected)
        {
            var folder = scratch.CreateSubdirectory(name);
            var db = Path.Combine(folder.FullName, "fixture.sqlite");
            var now = DateTimeOffset.UtcNow;
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + project, folder.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var first = store.CreateThread(project, "Fixture", firstTitle, Selection);
            var second = store.CreateThread(project, "Fixture", secondTitle, Selection);
            var firstAt = now.AddDays(firstDays);
            var secondAt = now.AddDays(secondDays);
            Stamp(first, firstAt);
            Stamp(second, secondAt);
            var firstStored = store.GetThread(first.ThreadId)!;
            var secondStored = store.GetThread(second.ThreadId)!;
            Require(firstStored.LastActivityAt == firstAt && secondStored.LastActivityAt == secondAt &&
                !firstStored.IsPinned && !secondStored.IsPinned && !firstStored.IsSettled && !secondStored.IsSettled,
                "both actual local persisted rows have exact activity offsets and equal lifecycle flags");
            if (openTitle is not null)
            {
                Require(openTitle == secondTitle, "the old activity control owns the synthetic persisted open score");
                store.WriteSetting(savedKey, new JsonArray(new JsonObject
                {
                    ["ThreadId"] = second.ThreadId,
                    // T3's opens.picks is empty. Native v1 stores the score on
                    // an unrelated carrier key, which cannot qualify as this query's pick.
                    ["Query"] = "UNRELATED",
                    ["At"] = now.AddDays(-1).ToString("O", CultureInfo.InvariantCulture),
                    ["Score"] = 12
                }).ToJsonString());
                var picks = store.ReadPaletteThreadPicks(DateTimeOffset.UtcNow);
                Require(picks.Count == 1 && picks[0].ThreadId == second.ThreadId &&
                    picks[0].At == now.AddDays(-1) && picks[0].Score == 12 &&
                    picks[0].HasOpenScore(DateTimeOffset.UtcNow) &&
                    !picks[0].Query.StartsWith(query.PalettePickKey, StringComparison.Ordinal),
                    "the actual SQLite decoder admits exactly the frozen score12/day-old open and no matching pick");
            }
            else Require(store.ReadPaletteThreadPicks(DateTimeOffset.UtcNow).Count == 0,
                "the recent-activity scenario contains no history boost");

            var before = store.ReadSetting(savedKey);
            var rawBefore = RawRows();
            var vm = new MainWindowViewModel(store) { ActiveThread = firstStored };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1125, Height = 740, DataContext = vm };
            Window? palette = null;
            try
            {
                main.Show();
                main.Activate();
                Pump(140);
                Require(vm.Threads.Single(thread => thread.ThreadId == first.ThreadId).LastActivityAt == firstAt &&
                    vm.Threads.Single(thread => thread.ThreadId == second.ThreadId).LastActivityAt == secondAt &&
                    vm.ActiveThread?.ThreadId == first.ThreadId && vm.OpenCommandPaletteCommand.CanExecute(null),
                    "the actual native workspace projects exact seeded activity and owns the palette command");
                var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                vm.OpenCommandPaletteCommand.Execute(null);
                WaitFor(() => paletteField.GetValue(main) is Window { IsVisible: true }, "the actual local command palette modal opened");
                var actualPalette = (Window)paletteField.GetValue(main)!;
                palette = actualPalette;
                var input = actualPalette.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "PaletteSearchBox");
                var results = actualPalette.GetVisualDescendants().OfType<ListBox>().Single(item => item.Name == "PaletteResults");
                WaitFor(() => input.IsEffectivelyVisible && (input.IsFocused || input.Focus()) && input.IsKeyboardFocusWithin,
                    "the actual palette search input owns physical text");
                actualPalette.KeyTextInput(queryText);
                WaitFor(() => input.Text == queryText && input.IsKeyboardFocusWithin &&
                    ThreadResults().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals([first.ThreadId, second.ThreadId]) &&
                    MountedResults().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals([first.ThreadId, second.ThreadId]),
                    "both exact persisted local conversations are actual results of the real palette query");
                var actual = ThreadResults();
                Require(actual.Select(row => row.Title).SequenceEqual(expected) &&
                    actual.Select(row => row.Id).SequenceEqual(expected.Select(title => title == firstTitle ? first.ThreadId : second.ThreadId)) &&
                    MountedResults().SequenceEqual(actual),
                    "the actual production palette orders the complete frozen result array by the intended affinity");
                Require(vm.ActiveThread?.ThreadId == first.ThreadId && vm.Threads.Count == 2 &&
                    store.ReadSetting(savedKey) == before && store.ReadComposerQueue().Count == 0,
                    "opening and searching the palette neither chooses a result nor records a new open");
                using var peer = new SqliteOrchestrationEngine(db);
                Require(peer.GetThread(first.ThreadId) is { } a && peer.GetThread(second.ThreadId) is { } b &&
                    a.LastActivityAt == firstAt && b.LastActivityAt == secondAt &&
                    a.Title == firstTitle && b.Title == secondTitle &&
                    a.Turns.Count == 0 && b.Turns.Count == 0 && RawRows().SequenceEqual(rawBefore),
                    "independent SQLite read preserves exact original raw payloads, timestamps and empty turns");
                Require(peer.ReadSetting(savedKey) == before && peer.ReadComposerQueue().Count == 0,
                    "the actual mounted search leaves the durable open history and queue unchanged");
                Console.WriteLine("Native palette frozen affinity scenario: " + name + " exact order.");
                (string? Id, string? Title) RowData(object? row) =>
                    (row?.GetType().GetProperty("ThreadId", hidden | BindingFlags.Public)?.GetValue(row) as string,
                        row?.GetType().GetProperty("Label")?.GetValue(row) as string);
                (string Id, string Title)[] ThreadResults() => results.Items.Cast<object>().Select(RowData)
                    .Where(row => row.Id is not null && row.Title is not null)
                    .Select(row => (row.Id!, row.Title!)).ToArray();
                (string Id, string Title)[] MountedResults() => results.GetVisualDescendants().OfType<ListBoxItem>()
                    .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
                    .Select(row => (Data: RowData(row.DataContext), Y: row.TranslatePoint(default, actualPalette)?.Y))
                    .Where(row => row.Y is not null && row.Data.Id is not null && row.Data.Title is not null)
                    .OrderBy(row => row.Y).Select(row => (row.Data.Id!, row.Data.Title!)).ToArray();
            }
            finally
            {
                if (palette?.IsVisible == true) palette.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            (string Id, string Time, string Json)[] RawRows()
            {
                using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
                sql.Open();
                using var command = sql.CreateCommand();
                command.CommandText = "SELECT thread_id, updated_at, payload_json FROM threads ORDER BY thread_id;";
                using var reader = command.ExecuteReader();
                var rows = new List<(string Id, string Time, string Json)>();
                while (reader.Read()) rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                return rows.ToArray();
            }

            void Stamp(ThreadRecord record, DateTimeOffset at)
            {
                // Test-only precise historical fixture, using the real native
                // schema and serialized record; no production timing override.
                using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
                sql.Open();
                using var command = sql.CreateCommand();
                command.CommandText = "UPDATE threads SET updated_at=$time, payload_json=$payload WHERE thread_id=$id;";
                command.Parameters.AddWithValue("$time", at.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(record with { LastActivityAt = at }, LiberCodeJsonContext.Default.ThreadRecord));
                command.Parameters.AddWithValue("$id", record.ThreadId);
                Require(command.ExecuteNonQuery() == 1, "the precise fixture timestamp updates exactly one synthetic thread");
            }
        }
    }
}
