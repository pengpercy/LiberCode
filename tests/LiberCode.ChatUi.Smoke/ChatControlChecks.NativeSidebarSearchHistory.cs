using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private sealed record SidebarHistoryFixture(Window Window, WorkspaceSidebar Sidebar, MainWindowViewModel Workspace,
        TextBox Input, ItemsControl Results);

    internal static void NativeSidebarSearchHistory()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-history-fixture";
        const string query = "search-";
        const string noMatch = "no matching thread";
        const string historyKey = "desktop.sidebar-search-history:v1";
        var root = Directory.CreateTempSubdirectory("lc-sidebar-search-history-");
        try
        {
            var database = Path.Combine(root.FullName, "sidebar.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:" + project, root.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var first = store.CreateThread(project, "Fixture", "search-first", Selection);
            var second = store.CreateThread(project, "Fixture", "search-second", Selection);
            var expected = new[] { first.ThreadId, second.ThreadId };
            store.WriteComposerDraft(first.ThreadId, "First retained draft");
            store.WriteComposerDraft(second.ThreadId, "Second retained draft");
            var original = Mount(store, second.ThreadId);
            try
            {
                TypeQuery(original, query);
                WaitFor(() => ResultIds(original).SetEquals(expected),
                    "two original title results are actually mounted before selecting one");
                HitClick(Result(original, first.ThreadId));
                WaitFor(() => original.Workspace.ActiveThread?.ThreadId == first.ThreadId &&
                    original.Input.Text == query && ResultIds(original).SetEquals(expected),
                    "the selected native route retains the exact query and both result rows");
                Require(original.Workspace.ComposerText == "First retained draft",
                    "the actual selected destination keeps its own draft");

                TypeQuery(original, noMatch);
                WaitFor(() => ResultIds(original).Count == 0 && original.Workspace.SearchResults.Count == 0,
                    "the typed native query truly has no results before Escape");
                Escape(original);
                Require(string.IsNullOrEmpty(original.Input.Text) && original.Workspace.ActiveThread?.ThreadId == first.ThreadId &&
                    !original.Results.IsEffectivelyVisible && store.ReadComposerDraft(first.ThreadId) == "First retained draft",
                    "real Escape exits search while preserving the selected destination and draft");
                Console.WriteLine("Native sidebar history preflight: exact two mounted results retained after routing; no-result Escape exited search.");
                WaitFor(() => Recent(original) is { IsEffectivelyVisible: true },
                    "W1056 red: Recent searches must appear after committing a result and escaping a no-result search.");

                var popup = OpenRecent(original);
                Require(Queries(popup).SequenceEqual([noMatch, query]), "history shows the exact two queries once, newest first");
                Pick(original, popup, query);
                WaitFor(() => original.Input.Text == query && original.Input.IsFocused && ResultIds(original).SetEquals(expected),
                    "choosing the saved query closes its popup, restores text and row identities, and actively refocuses the native field");
                var clearSearch = original.Sidebar.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && AutomationProperties.GetName(b) is "清除搜索" or "Clear search");
                HitClick(clearSearch);
                popup = OpenRecent(original);
                Require(Queries(popup).Count(x => x == query) == 1, "explicit native clear retains only one history copy of the query");
                Pick(original, popup, query);
                ClearHistory(original);
                WaitFor(() => string.IsNullOrEmpty(original.Input.Text) && Recent(original) is { IsEffectivelyVisible: false },
                    "clear history empties the active query and removes access to an empty history");
                Escape(original);
                Require(Recent(original) is { IsEffectivelyVisible: false }, "Escape on empty input cannot resurrect recently cleared history");

                // Second real window uses a separately opened engine against the same disk database.
                using var peerStore = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var peer = Mount(peerStore, second.ThreadId);
                try
                {
                    TypeQuery(peer, "other window");
                    Escape(peer);
                    WaitFor(() => peerStore.ReadSetting(historyKey)?.Contains("other window", StringComparison.Ordinal) == true,
                        "the second native window publishes its query into the shared local store");
                    TypeQuery(original, "current window");
                    Escape(original);
                    popup = OpenRecent(original);
                    Require(Queries(popup).SequenceEqual(["current window", "other window"]),
                        "the first native window merges a peer query instead of overwriting it");
                    Pick(original, popup, "current window");
                    peer.Window.Activate();
                    ClearHistory(peer);
                    original.Window.Activate();
                    Require(original.Input.Focus(), "returning to the first native window restores field ownership");
                    WaitFor(() => Recent(original) is { IsEffectivelyVisible: false },
                        "clearing history in the peer removes the first window's history after its observable refresh");
                    Require(original.Input.Text == "current window",
                        "a peer clearing shared history does not erase the actively typed buffer in another window");
                    // Local explicit clear before quota fixture, so the stale active buffer never contributes a record.
                    Escape(original);
                    if (Recent(original) is { IsEffectivelyVisible: true }) ClearHistory(original);
                }
                finally
                {
                    peer.Window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(peer.Workspace, null);
                }

                var before = store.ReadSetting(historyKey);
                Sql("CREATE TRIGGER reject_history_insert BEFORE INSERT ON app_settings WHEN NEW.key = '" + historyKey + "' BEGIN SELECT RAISE(ABORT, 'fixture history storage full'); END;");
                Sql("CREATE TRIGGER reject_history_update BEFORE UPDATE ON app_settings WHEN NEW.key = '" + historyKey + "' BEGIN SELECT RAISE(ABORT, 'fixture history storage full'); END;");
                try
                {
                    TypeQuery(original, query);
                    WaitFor(() => ResultIds(original).SetEquals(expected), "persistence rejection fixture still exposes both real history search results");
                    HitClick(Result(original, second.ThreadId));
                    WaitFor(() => original.Workspace.ActiveThread?.ThreadId == second.ThreadId &&
                        original.Input.Text == query && ResultIds(original).SetEquals(expected),
                        "a storage write rejection cannot block navigating the actual result or clear its query");
                    TypeQuery(original, "session only");
                    Escape(original);
                    popup = OpenRecent(original);
                    Require(Queries(popup).SequenceEqual(["session only", query]) && store.ReadSetting(historyKey) == before,
                        "the actual SQLite write veto keeps both queries usable for this window without pretending they reached disk");
                    ClearHistory(original, popup);
                    Require(Recent(original) is { IsEffectivelyVisible: false }, "clear also removes session-only history");
                }
                finally
                {
                    Sql("DROP TRIGGER reject_history_insert;");
                    Sql("DROP TRIGGER reject_history_update;");
                }
                Require(store.ReadComposerDraft(first.ThreadId) == "First retained draft" &&
                    store.ReadComposerDraft(second.ThreadId) == "Second retained draft" &&
                    store.GetThread(first.ThreadId)?.Turns.Count == 0 && store.GetThread(second.ThreadId)?.Turns.Count == 0 &&
                    store.ReadComposerQueue().Count == 0,
                    "history navigation and its fallback neither send nor mutate either saved draft");
                Console.WriteLine("Native sidebar history: result and Escape persisted, restore refocused, dedupe and clear worked in two windows, and rejected writes stayed in session.");
            }
            finally
            {
                original.Window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(original.Workspace, null);
            }

            void Sql(string commandText)
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = commandText;
                command.ExecuteNonQuery();
            }

            SidebarHistoryFixture
                Mount(SqliteOrchestrationEngine engine, string thread)
            {
                var workspace = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(thread) };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
                var sidebar = new WorkspaceSidebar { DataContext = workspace };
                var window = new Window { Width = 430, Height = 630, Content = sidebar };
                window.Show();
                window.Activate();
                Pump(100);
                return new(window, sidebar, workspace, sidebar.FindControl<TextBox>("ThreadSearchField")!,
                    sidebar.FindControl<ItemsControl>("ThreadSearchList")!);
            }

            static void TypeQuery(SidebarHistoryFixture context,
                string text)
            {
                context.Window.Activate();
                Require(context.Input.Focus(), "actual native search field takes keyboard focus");
                context.Input.Text = text; // Native two-way binding drives the real search; no history setter is called.
                WaitFor(() => context.Input.IsFocused && context.Workspace.SearchQuery == text,
                    "the newly bound query belongs to the focused real search field");
                Pump(120);
            }

            static void Escape(SidebarHistoryFixture context)
            {
                Require(context.Input.Focus(), "the search input owns the actual Escape key");
                context.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                context.Window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => string.IsNullOrEmpty(context.Input.Text) && !context.Workspace.IsSearchingThreads,
                    "the actual Escape key cleared the native search");
                Pump(100);
            }

            static Button? Recent(SidebarHistoryFixture context) =>
                context.Sidebar.FindControl<Button>("SidebarRecentSearchesButton");
            static IEnumerable<Button> Results(SidebarHistoryFixture context) =>
                context.Results.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Classes.Contains("searchResult") && b.DataContext is SidebarSearchRow);
            static HashSet<string> ResultIds(SidebarHistoryFixture context) =>
                Results(context).Select(b => ((SidebarSearchRow)b.DataContext!).Row.Thread.ThreadId).ToHashSet(StringComparer.Ordinal);
            static Button Result(SidebarHistoryFixture context, string id) =>
                Results(context).Single(b => ((SidebarSearchRow)b.DataContext!).Row.Thread.ThreadId == id);
            static (Flyout Flyout, Control Content) OpenRecent(SidebarHistoryFixture context)
            {
                context.Window.Activate();
                WaitFor(() => Recent(context) is { IsEffectivelyVisible: true }, "the named native history button becomes visible");
                var button = Recent(context)!;
                Require(button.Flyout is Flyout, "recent action has the native Flyout");
                var flyout = (Flyout)button.Flyout!;
                HitClick(button);
                WaitFor(() => flyout.IsOpen && flyout.Content is Control { Name: "SidebarRecentSearchesMenu", IsEffectivelyVisible: true } shown &&
                    shown.IsAttachedToVisualTree(), "the actual history menu is mounted in a visible popup root");
                return (flyout, (Control)flyout.Content!);
            }
            static string[] Queries((Flyout Flyout, Control Content) popup) =>
                popup.Content.GetVisualDescendants().OfType<Button>()
                    .Where(x => x.Name == "SidebarRecentSearchQuery" && x.IsEffectivelyVisible)
                    .Select(x => x.Content as string ?? throw new InvalidOperationException("the search history row must be literal text")).ToArray();
            static void Pick(SidebarHistoryFixture context,
                (Flyout Flyout, Control Content) popup, string text)
            {
                HitClick(popup.Content.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Name == "SidebarRecentSearchQuery" && b.IsEffectivelyVisible && (string?)b.Content == text));
                WaitFor(() => !popup.Flyout.IsOpen && context.Input.IsFocused && context.Input.Text == text,
                    "actual history row click closes the menu and restores exact focused search");
            }
            static void ClearHistory(SidebarHistoryFixture context,
                (Flyout Flyout, Control Content)? open = null)
            {
                var popup = open ?? OpenRecent(context);
                HitClick(popup.Content.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.Name == "SidebarClearRecentSearchesButton" && b.IsEffectivelyVisible));
                WaitFor(() => !popup.Flyout.IsOpen && Recent(context) is { IsEffectivelyVisible: false },
                    "actual clear-history button closes popup and hides the empty menu");
            }
            static void HitClick(Button button)
            {
                Point point = default;
                WaitFor(() => button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                    TopLevel.GetTopLevel(button) is { } host &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host) is { } translated &&
                    host.InputHitTest(point = translated) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "actual native button owns its pointer hit in the window or popup");
                var host = TopLevel.GetTopLevel(button)!;
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
