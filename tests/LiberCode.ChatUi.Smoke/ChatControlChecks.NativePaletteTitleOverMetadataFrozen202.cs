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
    internal static void NativePaletteTitleOverMetadataFrozen202()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string key = "palette.thread-picks.v1";
        using var scratch = new TempInspectorFindDirectory();
        Scenario("connect", "t3 connect", "Diagnose Connect provisioning failures",
            "t3/diagnose-connect", "T3 Connect Tunnel Lifecycle Review", "t3code");
        Console.WriteLine("Native palette title over metadata preflight: actual frozen t3 connect puts the exact title ahead of busy branch/project metadata.");
        Scenario("joined", "t3code", "Fix sidebar lag", "t3code/sidebar",
            "T3 Code vs Gemini Token Volume", "slophouse");
        Scenario("partial-final", "t3code", "Fix sidebar lag", "t3code/sidebar",
            "T3 Codebase Notes", "slophouse", expectTarget: false);
        Scenario("direct-pick", "t3code", "Fix sidebar lag", "t3code/sidebar",
            "T3 Code vs Gemini Token Volume", "slophouse", expectTarget: false, pick: "T3CODE");
        Scenario("prefix-pick", "t3code", "Fix sidebar lag", "t3code/sidebar",
            "T3 Code vs Gemini Token Volume", "slophouse", expectTarget: false, pick: "T3CODE AUDIT");
        Scenario("ordinary-exact-title", "t3code", "Fix sidebar lag", "t3code/sidebar",
            "T3code roadmap", "slophouse");
        Console.WriteLine("Native palette title over metadata controls: partial-final and exact/prefix pick retain ordinary order; existing direct title remains first.");
        Console.WriteLine("Native palette title over metadata accepted: both exact frozen local queries put the authored title first with actual mounted results and unchanged usage.");

        void Scenario(string name, string queryText, string busyTitle, string branch,
            string targetTitle, string targetProject, bool expectTarget = true, string? pick = null)
        {
            var folder = scratch.Root.CreateSubdirectory(name);
            var db = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            var busyRoot = folder.CreateSubdirectory("t3code");
            store.WriteSetting("project.location:t3code", busyRoot.FullName);
            if (targetProject != "t3code")
                store.WriteSetting("project.location:" + targetProject, folder.CreateSubdirectory(targetProject).FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var busy = store.CreateThread("t3code", "t3code", busyTitle, Selection);
            var target = store.CreateThread(targetProject, targetProject, targetTitle, Selection);
            var now = DateTimeOffset.UtcNow;
            Stamp(busy, now);
            Stamp(target, now.AddDays(-30));
            store.WriteThreadUiStates([KeyValuePair.Create(busy.ThreadId,
                new ThreadUiState(false, false, false, null, false, null, "refs/heads/" + branch, null))]);
            // Frozen opens.picks is empty; the existing native v1 score
            // carrier is deliberately unrelated to either physical query.
            store.WriteSetting(key, new JsonArray(new JsonObject
            {
                ["ThreadId"] = busy.ThreadId, ["Query"] = "UNRELATED",
                ["At"] = now.ToString("O", CultureInfo.InvariantCulture), ["Score"] = 6
            }).ToJsonString());
            if (pick is not null)
                store.RecordPaletteThreadPick(busy.ThreadId, pick, now);
            store.WriteComposerDraft(busy.ThreadId, "busy unsent");
            store.WriteComposerDraft(target.ThreadId, "target unsent");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var actualBusy = observer.GetThread(busy.ThreadId) ?? throw new InvalidOperationException("Missing busy fixture.");
            var actualTarget = observer.GetThread(target.ThreadId) ?? throw new InvalidOperationException("Missing title fixture.");
            var records = new[] { busy.ThreadId, target.ThreadId }.ToDictionary(id => id, Payload);
            var drafts = records.Keys.ToDictionary(id => id, observer.ReadComposerDraftWriteGuard);
            var states = observer.ReadThreadUiStates().OrderBy(pair => pair.Key).ToArray();
            var saved = observer.ReadSetting(key);
            var query = new ThreadSearchQuery(queryText);
            var picks = observer.ReadPaletteThreadPicks(DateTimeOffset.UtcNow);
            Require(actualBusy.Title == busyTitle && actualBusy.ProjectName == "t3code" && actualBusy.LastActivityAt == now &&
                actualTarget.Title == targetTitle && actualTarget.ProjectName == targetProject && actualTarget.LastActivityAt == now.AddDays(-30) &&
                !actualBusy.IsPinned && !actualTarget.IsPinned && !actualBusy.IsSettled && !actualTarget.IsSettled &&
                states.Any(pair => pair.Key == busy.ThreadId && pair.Value.Branch == "refs/heads/" + branch) &&
                picks.Count == (pick is null ? 1 : 2) && picks.Any(open => open.ThreadId == busy.ThreadId &&
                    open.At == now && open.Score == 6 && open.HasOpenScore(DateTimeOffset.UtcNow) &&
                    !open.Query.StartsWith(query.PalettePickKey, StringComparison.Ordinal)) &&
                (pick is null || picks.Any(open => open.ThreadId == busy.ThreadId && open.Query == pick &&
                    open.Score is null && open.Query.StartsWith(query.PalettePickKey, StringComparison.Ordinal))),
                "exact frozen local title, branch/project metadata, relative 30-day activity and unrelated score6 are durable");
            var vm = new MainWindowViewModel(store) { ActiveThread = actualBusy };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1280, Height = 880, DataContext = vm };
            Window? palette = null;
            try
            {
                main.Show(); main.Activate(); Pump(160);
                Require(vm.Threads.Count == 2 && vm.ActiveThread?.ThreadId == busy.ThreadId &&
                    vm.OpenCommandPaletteCommand.CanExecute(null), "the exact owned local workspace can open its actual palette");
                var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                vm.OpenCommandPaletteCommand.Execute(null);
                WaitFor(() => paletteField.GetValue(main) is Window { IsVisible: true }, "actual native palette mounted");
                var actual = (Window)paletteField.GetValue(main)!;
                palette = actual;
                var input = actual.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = actual.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                var searching = actual.GetType().GetField("_messageSearch", hidden)!;
                WaitFor(() => input.IsEffectivelyVisible && (input.IsFocused || input.Focus()) && input.IsKeyboardFocusWithin,
                    "the actual mounted palette field owns physical query input");
                actual.KeyTextInput(queryText);
                var ids = new[] { busy.ThreadId, target.ThreadId }.ToHashSet(StringComparer.Ordinal);
                WaitFor(() => input.Text == queryText && input.IsKeyboardFocusWithin && searching.GetValue(actual) is null &&
                    Rows().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(ids) &&
                    Mounted().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(ids),
                    "both exact frozen local conversation results are mounted after the physical query and message lane settlement");
                var rows = Rows();
                var mounted = Mounted();
                Require(rows.Length == 2 && mounted.SequenceEqual(rows) &&
                    rows.Any(row => row.Id == busy.ThreadId && row.Title == busyTitle && row.Project == "t3code" && row.Branch == branch) &&
                    rows.Any(row => row.Id == target.ThreadId && row.Title == targetTitle && row.Project == targetProject && row.Branch == "") &&
                    input.IsFocused && Durable(),
                    "exact local result identities, project/branch and actual mounted order with no action or usage change");
                Console.WriteLine($"Native palette frozen :202 {name}: query={queryText}; first={rows[0].Title}; titleScore={query.ScorePaletteTerm(targetTitle)}; busyProjectScore={query.ScorePaletteTerm("t3code")}.");
                if (name == "joined" && rows.Select(row => row.Id).SequenceEqual([busy.ThreadId, target.ThreadId]) &&
                    query.ScorePaletteTerm(targetTitle) >= 0 && query.ScorePaletteTerm(targetTitle) < query.ScorePaletteTerm("t3code"))
                    Console.WriteLine("Native palette title over metadata actual mismatch: after the first frozen query passed, the second mounted t3code query wrongly ranks the busy metadata-only conversation above the joined authored title.");
                if (expectTarget)
                    Require(rows[0].Id == target.ThreadId && rows[0].Title == targetTitle,
                        "native frozen palette title over metadata red: the authored title must rank above the busy branch/project-only result in " + name);
                else
                    Require(rows[0].Id == busy.ThreadId && rows[0].Title == busyTitle,
                        "guard: partial joined word or existing explicit query pick keeps original metadata-first order in " + name);
                Require(Durable(), "physical palette lookup alone leaves both exact persisted conversations and usage unchanged");

                (string? Id, string? Title, string? Project, string? Branch) Data(object? item) =>
                    (item?.GetType().GetProperty("ThreadId", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("Label", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("Keywords", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("BranchTerm", members)?.GetValue(item) as string);
                (string Id, string Title, string Project, string Branch)[] Rows() => results.Items.Cast<object>().Select(Data)
                    .Where(row => row.Id is not null && row.Title is not null && row.Project is not null)
                    .Select(row => (row.Id!, row.Title!, row.Project!, row.Branch ?? "")).ToArray();
                (string Id, string Title, string Project, string Branch)[] Mounted() =>
                    results.GetVisualDescendants().OfType<ListBoxItem>()
                    .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
                    .Select(row => (Data: Data(row.DataContext), Y: row.TranslatePoint(default, actual)?.Y))
                    .Where(row => row.Y is not null && row.Data.Id is not null && row.Data.Title is not null && row.Data.Project is not null)
                    .OrderBy(row => row.Y).Select(row => (row.Data.Id!, row.Data.Title!, row.Data.Project!, row.Data.Branch ?? "")).ToArray();
            }
            finally
            {
                if (palette?.IsVisible == true) palette.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
            string Payload(string id) => JsonSerializer.Serialize(observer.GetThread(id), LiberCodeJsonContext.Default.ThreadRecord);
            bool Durable() => vm.ActiveThread?.ThreadId == busy.ThreadId && observer.ListThreads().Count == 2 &&
                records.All(pair => Payload(pair.Key) == pair.Value &&
                    observer.ReadComposerDraftWriteGuard(pair.Key) == drafts[pair.Key]) &&
                observer.ReadThreadUiStates().OrderBy(pair => pair.Key).SequenceEqual(states) &&
                observer.ReadSetting(key) == saved && observer.ReadComposerQueue().Count == 0;
            void Stamp(ThreadRecord record, DateTimeOffset at)
            {
                using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
                sql.Open();
                using var command = sql.CreateCommand();
                command.CommandText = "UPDATE threads SET updated_at=$time, payload_json=$payload WHERE thread_id=$id;";
                command.Parameters.AddWithValue("$time", at.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(record with { LastActivityAt = at }, LiberCodeJsonContext.Default.ThreadRecord));
                command.Parameters.AddWithValue("$id", record.ThreadId);
                Require(command.ExecuteNonQuery() == 1, "exact synthetic activity timestamp is stored");
            }
        }
    }
}
