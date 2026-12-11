using System.Reflection;
using Microsoft.Data.Sqlite;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native analogue of frozen T3 ThreadSearch.test.ts:604 and :668.
    private static void OlderSettledSidebarSearch()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-old-settled-search-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            const string scope = "forest";
            const string other = "another-workspace";
            store.WriteSetting("project.location:" + scope, fixture.CreateSubdirectory("forest").FullName);
            store.WriteSetting("project.location:" + other, fixture.CreateSubdirectory("elsewhere").FullName);
            var now = DateTimeOffset.UtcNow;
            var fresh = Enumerable.Range(0, ThreadSearchQuery.SidebarTitleLimit)
                .Select(index => store.CreateThread(scope, "Fixture Forest", "kestrel", Selection)).ToArray();
            var titleOnly = store.CreateThread(scope, "Fixture Forest", "Kestrel nesting notes", Selection);
            store.AppendTurn(titleOnly.ThreadId, "A title-only discussion", "No matching phrase here", Selection);
            var promptOnly = store.CreateThread(scope, "Fixture Forest", "Old field journal", Selection);
            var searchable = store.AppendTurn(promptOnly.ThreadId, "A kestrel sighting near the hill", "", Selection);
            var hidden = store.CreateThread(scope, "Fixture Forest", "Kestrel hidden tags", Selection);
            store.AppendTurn(hidden.ThreadId, "kestrel tag negative", "", Selection);
            store.SetThreadTag(hidden.ThreadId, "exclude-fixture", true);
            store.WriteSetting("workspace.sidebar.hidden-thread-tags", "exclude-fixture");
            var archived = store.CreateThread(scope, "Fixture Forest", "Kestrel archived", Selection);
            store.AppendTurn(archived.ThreadId, "kestrel archived negative", "", Selection);
            var foreign = store.CreateThread(other, "Fixture Other", "Kestrel another project", Selection);
            store.AppendTurn(foreign.ThreadId, "kestrel foreign negative", "", Selection);
            var active = store.CreateThread(scope, "Fixture Forest", "Long-open skestrelwatch draft", Selection);
            string childId;
            using (var tasks = new DelegationCoordinator(store, (_, _) =>
                       Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "done"))))
            {
                var parent = fresh[0];
                var child = tasks.Start(new(parent, "fixture-run", fixture.FullName, Selection, "fixture",
                    "Kestrel detached delegated notes", DelegationIsolation.Shared, parent.RuntimeMode, parent.InteractionMode, WakeParent: false));
                childId = child.ChildThreadId!;
                Await(() => tasks.FindByChild(childId)?.State == DelegatedTaskState.Completed, "the fake local delegated conversation is stored");
                store.AppendTurn(childId, "kestrel delegated negative", "", Selection);
            }

            store.WriteThreadUiStates(fresh.Select(row => State(row.ThreadId, now.AddMinutes(-1)))
                .Concat([State(titleOnly.ThreadId, now.AddMonths(-8)), State(promptOnly.ThreadId, now.AddMonths(-7)),
                    State(hidden.ThreadId, now.AddYears(-1)), State(archived.ThreadId, now.AddYears(-1), archived: true),
                    State(foreign.ThreadId, now.AddYears(-1)), State(childId, now.AddYears(-1))]).ToArray());
            // The metadata ranker also uses LastActivityAt; setting only
            // SettledAt would leave the freshly seeded old rows looking new.
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
                       { DataSource = Path.Combine(fixture.FullName, "workspace.db"), Pooling = false }.ToString()))
            {
                db.Open();
                using var age = db.CreateCommand();
                age.CommandText = """
                    UPDATE threads SET updated_at = $at, payload_json = json_set(payload_json, '$.lastActivityAt', $at)
                    WHERE thread_id IN ($title, $prompt);
                    """;
                age.Parameters.AddWithValue("$at", now.AddMonths(-7).ToString("O", System.Globalization.CultureInfo.InvariantCulture));
                age.Parameters.AddWithValue("$title", titleOnly.ThreadId);
                age.Parameters.AddWithValue("$prompt", promptOnly.ThreadId);
                Require(age.ExecuteNonQuery() == 2, "both old local conversations have real persisted older activity");
            }
            var vm = new MainWindowViewModel(store) { ActiveThread = fresh[0] };
            vm.ToggleProjectFilter(fresh[0]);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 460, Height = 760, Content = sidebar };
            window.Show();
            try
            {
                Pump(250);
                Require(vm.SettledThreads.Any(row => row.Thread.ThreadId == titleOnly.ThreadId) &&
                    !vm.VisibleSettledThreads.Any(row => row.Thread.ThreadId == titleOnly.ThreadId),
                    "the target is genuinely settled eight months earlier and below the initial shelf");
                var field = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                field.Focus();
                field.Text = "kestrel";
                Await(() => !vm.IsSearchingMessages && vm.SearchResults.Count > 0, "the real sidebar completes the scoped query");
                var hits = vm.SearchResults.ToArray();
                var ids = hits.Select(hit => hit.Row.Thread.ThreadId).ToArray();
                var titleIndex = Array.IndexOf(ids, titleOnly.ThreadId);
                var promptIndex = Array.IndexOf(ids, promptOnly.ThreadId);
                Require(titleIndex >= ThreadSearchQuery.SidebarTitleLimit && promptIndex > titleIndex &&
                    hits[titleIndex].Message is null && hits[promptIndex].Message?.TurnId == searchable.TurnId,
                    "An older settled title-only conversation remains findable after the ordinary title quota and precedes the old prompt hit.");
                Require(ids.Length == ids.Distinct().Count() &&
                    ids.Intersect([hidden.ThreadId, archived.ThreadId, foreign.ThreadId, active.ThreadId, childId]).Any() == false,
                    "the supplemental path never duplicates hits or reintroduces filtered, archived, delegated, foreign or open overflow titles");
                field.Text = "ke";
                Require(!vm.IsSearchingMessages && vm.SearchResults.Any(hit => hit.Row.Thread.ThreadId == titleOnly.ThreadId) &&
                    vm.SearchResults.All(hit => hit.Message is null) &&
                    !vm.SearchResults.Any(hit => hit.Row.Thread.ThreadId == promptOnly.ThreadId),
                    "the native short title-only search recovers the older title without exposing prompt rows");
                field.Text = "kestrel";
                Await(() => !vm.IsSearchingMessages && vm.SearchResults.Any(hit => hit.Row.Thread.ThreadId == promptOnly.ThreadId),
                    "the full query restores its older prompt match for keyboard selection");
                // The recent title rows and the old supplemental title are
                // still part of the actual sidebar's keyboard result list.
                field.Focus();
                Press(Key.Up, PhysicalKey.ArrowUp);
                Require(vm.SearchResults.Single(hit => hit.IsHighlighted).Row.Thread.ThreadId == promptOnly.ThreadId,
                    "the old prompt is keyboard reachable at the end of the scoped results");
                Press(Key.Enter, PhysicalKey.Enter);
                Await(() => vm.ActiveThread?.ThreadId == promptOnly.ThreadId && vm.HasThreadFindMatches,
                    "opening the old prompt navigates to its own conversation and real match");

                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(70);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }

        static KeyValuePair<string, ThreadUiState> State(string id, DateTimeOffset date, bool archived = false) =>
            new(id, new(false, true, archived, null, true, null, null, null) { SettledAt = date });

        static void Await(Func<bool> ready, string explanation)
        {
            for (var time = 0; !ready() && time < 8000; time += 20) Pump(20);
            Require(ready(), explanation);
        }
    }
}
