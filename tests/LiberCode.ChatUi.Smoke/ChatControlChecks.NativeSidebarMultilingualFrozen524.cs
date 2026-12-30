using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadSearch.test.ts:524. This exercises the existing loaded
    // native local sidebar search, not T3's SQL endpoint or FTS-drop fallback.
    internal static void NativeSidebarMultilingualFrozen524()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture";
        using var scratch = new TempInspectorFindDirectory();
        Scenario(expanded: false);
        Console.WriteLine("Native sidebar multilingual initial vectors accepted: actual Korean, Japanese, Chinese, short FTS/camel and accented prefix results with exact stored source.");
        Scenario(expanded: true);
        Console.WriteLine("Native sidebar multilingual expanded vectors accepted: actual mixed accent/CJK, accented plain spelling and whole Rust before newer trust, immutable local index.");
        Console.WriteLine("Native sidebar multilingual frozen 524 accepted: exact mounted local body matches and rank across scripts, no source, index, draft or queue changes.");

        void Scenario(bool expanded)
        {
            var folder = scratch.Root.CreateSubdirectory(expanded ? "expanded" : "initial");
            var root = folder.CreateSubdirectory("checkout");
            var db = Path.Combine(folder.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root.FullName);
            var home = store.CreateThread(project, "Local", "Landing", Selection);
            var scripts = store.CreateThread(project, "Local", "One", Selection);
            var drafts = store.CreateThread(project, "Local", "Two", Selection);
            var addresses = store.CreateThread(project, "Local", "Three", Selection);
            var fixtures = new List<ThreadRecord> { home, scripts, drafts, addresses };
            var raw = new Dictionary<string, List<(ChatTurnRecord Turn, bool User, string Literal)>>(StringComparer.Ordinal);
            var execution = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed,
                Started: true, ProviderCompletedAt: DateTimeOffset.UtcNow);
            ChatTurnRecord Add(ThreadRecord thread, bool user, string literal)
            {
                var turn = store.AppendTurn(thread.ThreadId, user ? literal : "", user ? "" : literal,
                    Selection, execution: execution);
                if (!raw.TryGetValue(thread.ThreadId, out var list))
                    raw[thread.ThreadId] = list = new();
                list.Add((turn, user, literal));
                return turn;
            }
            var ko = Add(scripts, true, "검색 기능을 고쳐 주세요");
            var ja = Add(scripts, true, "がんばって検索します");
            var zh = Add(scripts, true, "明天部署到生产环境");
            var fts = Add(scripts, false, "the FTS index is ready");
            Add(drafts, false, "saved two drafts and shifts");
            var camel = Add(scripts, false, "Configure enableFTS today");
            var accented = Add(scripts, true, "Review Résumé indexing");
            var address = Add(addresses, true, "This addresses Résumé indexing");
            ThreadRecord? resume = null, rust = null, trust = null;
            ChatTurnRecord? plainResume = null, rustTurn = null, trustTurn = null;
            if (expanded)
            {
                resume = store.CreateThread(project, "Local", "Four", Selection);
                plainResume = Add(resume, true, "Review resume 部署");
                rust = store.CreateThread(project, "Local", "Five", Selection);
                rustTurn = Add(rust, false, "Rust rewrite notes");
                trust = store.CreateThread(project, "Local", "Six", Selection);
                trustTurn = Add(trust, true, "We trust the build");
                fixtures.AddRange([resume, rust, trust]);
            }
            foreach (var thread in fixtures) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.ThreadId);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var saved = fixtures.ToDictionary(thread => thread.ThreadId,
                thread => observer.GetThread(thread.ThreadId) ?? throw new InvalidOperationException("Missing exact fixture."),
                StringComparer.Ordinal);
            var sourceBefore = saved.ToDictionary(pair => pair.Key, pair => Exact(pair.Value), StringComparer.Ordinal);
            var draftsBefore = saved.Keys.ToDictionary(id => id, id => observer.ReadComposerDraftWriteGuard(id), StringComparer.Ordinal);
            var indexBefore = IndexRows();
            Require(observer.ListThreads().Count == fixtures.Count && indexBefore.Count == fixtures.Count &&
                saved.Values.All(record => record.ProjectId == project && record.ProjectName == "Local" &&
                    record.ImportedConversation is null && record.LocalSideChatParentId is null && record.ForkedFrom is null &&
                    !record.IsPinned && !record.IsSettled &&
                    indexBefore.TryGetValue(record.ThreadId, out var index) && index.Title == record.Title &&
                    record.Turns.Count == (raw.GetValueOrDefault(record.ThreadId)?.Count ?? 0) &&
                    (raw.GetValueOrDefault(record.ThreadId) ?? []).All(source =>
                        record.Turns.Any(turn => turn.TurnId == source.Turn.TurnId &&
                            turn.Execution is { Started: true, Status: ThreadStatus.Completed } &&
                            turn.UserMessage == (source.User ? source.Literal : "") &&
                            turn.AssistantMarkdown == (source.User ? "" : source.Literal)) &&
                        index.Content.Contains(source.Literal, StringComparison.Ordinal))) &&
                (!expanded || saved[rust!.ThreadId].LastActivityAt < saved[trust!.ThreadId].LastActivityAt) &&
                observer.ReadComposerQueue().Count == 0,
                "exact frozen role/text vectors, older Rust, independent persisted thread and real native FTS rows are intact before opening");

            var vm = new MainWindowViewModel(store) { ActiveThread = saved[home.ThreadId], IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ToggleProjectFilter(saved[home.ThreadId]);
            var window = new MainWindow { Width = 1280, Height = 900, DataContext = vm };
            try
            {
                window.Show(); window.Activate(); Pump(180);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var field = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                var results = sidebar.FindControl<ItemsControl>("ThreadSearchList")!;
                Require(window.IsActive && field.IsEffectivelyVisible && field.Focus() && field.IsFocused &&
                    vm.ActiveThread?.ThreadId == home.ThreadId && vm.Threads.Count == fixtures.Count && Durable(),
                    "actual focused sidebar search and exact local landing owner are mounted without sending");
                if (!expanded)
                {
                    Query("검색 기능", [scripts.ThreadId], [(scripts.ThreadId, [ko.TurnId], ["검색", "기능"])]);
                    Query("がんばって", [scripts.ThreadId], [(scripts.ThreadId, [ja.TurnId], ["がんばって"])]);
                    Query("部署", [scripts.ThreadId], [(scripts.ThreadId, [zh.TurnId], ["部署"])]);
                    Query("fts", [scripts.ThreadId], [(scripts.ThreadId, [fts.TurnId, camel.TurnId], ["FTS"])]);
                    Query("enable", [scripts.ThreadId], [(scripts.ThreadId, [camel.TurnId], ["enable"])]);
                    Query("res", [scripts.ThreadId, addresses.ThreadId],
                        [(scripts.ThreadId, [accented.TurnId], ["Rés"]), (addresses.ThreadId, [address.TurnId], ["Rés"])],
                        exactOrder: false);
                    // Extra native bounded-search controls, not new frozen cases.
                    Query("ft", [], []);
                    Query("部", [], []);
                }
                else
                {
                    var resumeId = resume!.ThreadId;
                    Query("résumé 部署", [resumeId], [(resumeId, [plainResume!.TurnId], ["resume", "部署"])]);
                    Query("resume 部署", [resumeId], [(resumeId, [plainResume!.TurnId], ["resume", "部署"])]);
                    Query("résumé", [scripts.ThreadId, addresses.ThreadId, resumeId],
                        [(scripts.ThreadId, [accented.TurnId], ["Résumé"]), (addresses.ThreadId, [address.TurnId], ["Résumé"]),
                         (resumeId, [plainResume!.TurnId], ["resume"])], exactOrder: false);
                    var rustId = rust!.ThreadId;
                    var trustId = trust!.ThreadId;
                    Query("rust", [rustId, trustId],
                        [(rustId, [rustTurn!.TurnId], ["Rust"]), (trustId, [trustTurn!.TurnId], ["rust"])],
                        requireQualityOrder: true);
                    // The T3 case repeats these after deleting its FTS table.
                    // Here they repeat on the native loaded-body route without
                    // altering either the real index or its schema.
                    Query("検索", [scripts.ThreadId], [(scripts.ThreadId, [ja.TurnId], ["検索"])]);
                    Query("fts", [scripts.ThreadId], [(scripts.ThreadId, [fts.TurnId, camel.TurnId], ["FTS"])]);
                }
                Require(Durable() && !root.EnumerateFileSystemInfos().Any() &&
                    !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null &&
                    vm.ActiveThread?.ThreadId == home.ThreadId && vm.ComposerText == "draft:" + home.ThreadId,
                    "all physical query transitions keep the same active owner, source/index/drafts/queue, and open no files");

                void Query(string text, string[] expected, (string Id, string[] Turns, string[] Highlights)[] receipts,
                    bool exactOrder = true, bool requireQualityOrder = false)
                {
                    var query = new ThreadSearchQuery(text);
                    Require(query.RankMetadata(saved.Values.Select(thread =>
                        new ThreadSearchEntry(thread, thread.Title, thread.ProjectName, null, null)).ToArray()).Count == 0,
                        "neutral fixture titles and project do not shadow exact body result: " + text);
                    Require(field.Focus(), "actual sidebar input retains physical query focus");
                    window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                    window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                    window.KeyTextInput(text);
                    WaitFor(() => field.Text == text && vm.SearchQuery == text && !vm.IsSearchingMessages &&
                        vm.SearchResults.All(row => row.Query.LiteralQuery == text) &&
                        Mounted().Length == vm.SearchResults.Count &&
                        Mounted().All(item => vm.SearchResults.Any(row => ReferenceEquals(row, item.Row))),
                        "physical query settled with exact current mounted owner set: " + text);
                    var rows = vm.SearchResults.ToArray();
                    var mounted = Mounted();
                    var actual = rows.Select(row => row.Row.Thread.ThreadId).ToArray();
                    var correct = exactOrder ? actual.SequenceEqual(expected) :
                        actual.Length == expected.Length && actual.ToHashSet(StringComparer.Ordinal).SetEquals(expected);
                    Console.WriteLine($"Native multilingual query {JsonSerializer.Serialize(text)} actual={JsonSerializer.Serialize(rows.Select(row => new { row.Row.Thread.Title, Row = row.Message?.TurnId, row.HintText, Quality = row.Message?.Quality }).ToArray())}");
                    Require(correct && mounted.Select(item => item.Row).SequenceEqual(rows),
                        "exact frozen physical message-only result membership and displayed order: " + text);
                    foreach (var (id, turns, highlights) in receipts)
                    {
                        var row = rows.Single(candidate => candidate.Row.Thread.ThreadId == id);
                        var card = mounted.Single(candidate => ReferenceEquals(candidate.Row, row)).Button;
                        var hint = card.GetVisualDescendants().OfType<HighlightedSearchText>().Single(control =>
                            control.IsEffectivelyVisible && control.Classes.Contains("muted"));
                        var message = row.Message;
                        Require(message is not null && turns.Contains(message.TurnId) && message.AttachmentIndex is null &&
                            query.FindMessages(saved[id]).Any(hit => hit == message) &&
                            raw[id].Single(source => source.Turn.TurnId == message.TurnId) is var source &&
                            source.User == message.IsUser && source.Literal == message.Snippet &&
                            row.HintText == source.Literal && hint.Value == source.Literal &&
                            ReferenceEquals(hint.DataContext, row) && hint.Query?.LiteralQuery == text &&
                            string.Concat(hint.Inlines!.OfType<Run>().Select(run => run.Text)) == source.Literal &&
                            highlights.All(highlight => hint.Inlines!.OfType<Run>().Any(run =>
                                run.FontWeight == FontWeight.SemiBold && run.Text == highlight)),
                            "actual mounted original literal receipt and selected Unicode highlight preserve source spelling: " + text);
                    }
                    Require((!requireQualityOrder || rows.Length == 2 && rows[0].Message!.Quality > rows[1].Message!.Quality) &&
                        field.IsFocused && vm.ActiveThread?.ThreadId == home.ThreadId && Durable(),
                        "the frozen quality ordering and each physical query leave exact durable owners unchanged: " + text);
                }
                (Button Button, SidebarSearchRow Row)[] Mounted() => results.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Bounds.Height > 0 &&
                        button.Classes.Contains("searchResult") && button.DataContext is SidebarSearchRow)
                    .Select(button => (Button: button, Row: (SidebarSearchRow)button.DataContext!, Y: button.TranslatePoint(default, window)?.Y))
                    .Where(item => item.Y is not null).OrderBy(item => item.Y).Select(item => (item.Button, item.Row)).ToArray();
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            static string Exact(ThreadRecord thread) => JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
            Dictionary<string, (string Title, string Content)> IndexRows()
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT thread_id, title, content FROM threads_fts ORDER BY thread_id";
                using var reader = command.ExecuteReader();
                var rows = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
                while (reader.Read()) rows.Add(reader.GetString(0), (reader.GetString(1), reader.GetString(2)));
                return rows;
            }
            bool Durable()
            {
                var index = IndexRows();
                return observer.ListThreads().Count == fixtures.Count &&
                    sourceBefore.All(pair => observer.GetThread(pair.Key) is { } thread && Exact(thread) == pair.Value) &&
                    draftsBefore.All(pair => observer.ReadComposerDraftWriteGuard(pair.Key) == pair.Value) &&
                    index.Count == indexBefore.Count && indexBefore.All(pair => index.TryGetValue(pair.Key, out var value) && value == pair.Value) &&
                    observer.ReadComposerQueue().Count == 0;
            }
        }
    }
}
