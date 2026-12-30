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
    internal static void NativeSidebarGlobSnippetFrozen816()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-glob-snippet";
        const string queryText = "Lint";
        const string frozen = "Lint `src/**/*.ts` and **/*.tsx files";
        const string expected = "Lint src/**/*.ts and **/*.tsx files";
        const string legacy = "Lint src//*.ts and /*.tsx files";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var db = Path.Combine(fixture.Root.FullName, "workspace.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var home = store.CreateThread(project, "Local", "Landing", Selection);
        var target = store.CreateThread(project, "Local", "Frozen code", Selection);
        var emphasis = store.CreateThread(project, "Local", "Emphasis", Selection);
        var link = store.CreateThread(project, "Local", "Reference destination", Selection);
        var citation = store.CreateThread(project, "Local", "Citation", Selection);
        var peer = store.CreateThread(project, "Local", "Other code", Selection);
        var mixed = store.CreateThread(project, "Local", "Mixed emphasis", Selection);
        var user = store.CreateThread(project, "Local", "Authored", Selection);
        var work = store.CreateThread(project, "Local", "Final work", Selection);
        var execution = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed,
            Started: true, ProviderCompletedAt: DateTimeOffset.UtcNow);
        ChatTurnRecord Add(ThreadRecord thread, string text, string prompt = "Saved prompt", TurnWorkLog? log = null) =>
            store.AppendTurn(thread.ThreadId, prompt, text, Selection, execution: execution, workLog: log);
        var targetTurn = Add(target, frozen);
        Add(emphasis, "Lint **bold** and `code` here");
        Add(link, "Lint [visible](https://hidden-link.invalid/private-link-needle)");
        Add(citation, "Lint :codex-file-citation{path=\"file:///offline-hidden/citationneedle.md\"}");
        Add(peer, "Lint `elsewhere/**/entry.ts` and **/*.tsx files"); // unadmitted glob syntax
        Add(mixed, "Lint `src/**/*.ts` and **bold** files");
        Add(user, "Unrelated settled answer", frozen);
        Add(work, frozen, log: new("00:00", 1000, [], "Lint **settled** only"));
        var fixtures = new[] { target, emphasis, link, citation, peer, mixed, user, work };
        foreach (var thread in fixtures) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.ThreadId);
        store.WriteComposerDraft(home.ThreadId, "landing draft");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var query = new ThreadSearchQuery(queryText);
        var titleEntries = fixtures.Append(home).Select(thread => observer.GetThread(thread.ThreadId)!).Select(thread =>
            new ThreadSearchEntry(thread, thread.Title, thread.ProjectName, null, null)).ToArray();
        Require(query.RankMetadata(titleEntries).Count == 0,
            "the exact synthetic ordinary titles admit no metadata or typo hit before physical body search");
        var ranked = fixtures.ToDictionary(thread => thread.ThreadId, thread =>
            query.FindMessages(observer.GetThread(thread.ThreadId)!).Single(), StringComparer.Ordinal);
        var sourceBefore = Sources();
        var indexBefore = IndexRows();
        Require(ranked[target.ThreadId] is { IsUser: false } initial && initial.TurnId == targetTurn.TurnId &&
            initial.Snippet == legacy && ThreadFind.VisibleMarkdown(frozen) == expected &&
            ranked[emphasis.ThreadId].Snippet == "Lint bold and code here" &&
            ranked[link.ThreadId].Snippet == "Lint visible" &&
            ranked[work.ThreadId].Snippet == "Lint settled only" && ranked[user.ThreadId].IsUser,
            "the actual durable search retains legacy ranked receipt and the existing transcript already projects literal globstars");
        var vm = new MainWindowViewModel(store) { ActiveThread = home, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.ToggleProjectFilter(home);
        var window = new MainWindow { Width = 1400, Height = 900, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(220);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var field = sidebar.FindControl<TextBox>("ThreadSearchField")!;
            var results = sidebar.FindControl<ItemsControl>("ThreadSearchList")!;
            Require(field.IsEffectivelyVisible && field.Focus() && field.IsFocused && vm.ActiveThread?.ThreadId == home.ThreadId,
                "the actual focused sidebar search input belongs to the ordinary local landing view");
            window.KeyTextInput(queryText);
            WaitFor(() => field.Text == queryText && vm.SearchQuery == queryText && !vm.IsSearchingMessages &&
                vm.SearchResults.Count == fixtures.Length && fixtures.All(thread => RowButton(thread.ThreadId) is not null),
                "physical query mounts all exact native message-only result owners");
            var controls = fixtures.Where(thread => thread.ThreadId != target.ThreadId).ToArray();
            if (!controls.All(thread => Row(thread.ThreadId).Message == ranked[thread.ThreadId] &&
                Row(thread.ThreadId).HintText == ranked[thread.ThreadId].Snippet &&
                Hint(thread.ThreadId).Value == ranked[thread.ThreadId].Snippet))
            {
                foreach (var thread in fixtures)
                {
                    var actual = Row(thread.ThreadId);
                    var recorded = ranked[thread.ThreadId];
                    var mounted = Hint(thread.ThreadId);
                    Console.WriteLine($"Native sidebar glob diagnostic [{thread.Title}]: messageEqual={actual.Message == recorded}, actualIsUser={actual.Message?.IsUser}, expectedIsUser={recorded.IsUser}, turnEqual={actual.Message?.TurnId == recorded.TurnId}, actualQuality={actual.Message?.Quality}, expectedQuality={recorded.Quality}, attachmentEqual={actual.Message?.AttachmentIndex == recorded.AttachmentIndex}, occurrenceEqual={actual.Message?.RankedPlainOccurrence == recorded.RankedPlainOccurrence}, hintEqual={actual.HintText == recorded.Snippet}, valueEqual={mounted.Value == recorded.Snippet}, mountedOwner={ReferenceEquals(mounted.DataContext, actual)}, visible={mounted.IsEffectivelyVisible}");
                    Console.WriteLine($"Native sidebar glob diagnostic [{thread.Title}] actualMessage={JsonSerializer.Serialize(actual.Message?.Snippet)}, actualHint={JsonSerializer.Serialize(actual.HintText)}, mountedValue={JsonSerializer.Serialize(mounted.Value)}, expectedMessage={JsonSerializer.Serialize(recorded.Snippet)}");
                    var actualTurn = actual.Row.Thread.Turns.SingleOrDefault(saved => saved.TurnId == actual.Message?.TurnId);
                    var durableTurn = observer.GetThread(thread.ThreadId)!.Turns.SingleOrDefault(saved => saved.TurnId == recorded.TurnId);
                    Console.WriteLine($"Native sidebar glob diagnostic [{thread.Title}] sourceEqual={actualTurn is not null && durableTurn is not null && JsonSerializer.Serialize(actualTurn, LiberCodeJsonContext.Default.ChatTurnRecord) == JsonSerializer.Serialize(durableTurn, LiberCodeJsonContext.Default.ChatTurnRecord)}, actualUser={JsonSerializer.Serialize(actualTurn?.UserMessage)}, actualAssistant={JsonSerializer.Serialize(actualTurn?.AssistantMarkdown)}, actualWorkFinal={JsonSerializer.Serialize(actualTurn?.WorkLog?.FinalMarkdown)}");
                }
            }
            Require(controls.All(thread => Row(thread.ThreadId).Message == ranked[thread.ThreadId] &&
                Row(thread.ThreadId).HintText == ranked[thread.ThreadId].Snippet &&
                Hint(thread.ThreadId).Value == ranked[thread.ThreadId].Snippet),
                "ordinary emphasis/link/citation, unsupported peer code, user prompt and final work-log display remain on existing ranked route");
            var row = Row(target.ThreadId);
            var button = RowButton(target.ThreadId)!;
            var hint = Hint(target.ThreadId);
            var runs = hint.Inlines!.OfType<Run>().ToArray();
            var spans = hint.Query!.HighlightSpans(hint.Value);
            Require(row.Message == ranked[target.ThreadId] && ReferenceEquals(hint.DataContext, row) &&
                vm.SearchResults.Contains(row) && ReferenceEquals(button.DataContext, row) &&
                hint.IsEffectivelyVisible && hint.Bounds.Width > 0 && hint.Bounds.Height > 0 &&
                window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)) &&
                spans.SequenceEqual([new SearchSpan(0, 4)]) && runs.Count(run => run.FontWeight == FontWeight.SemiBold) == 1 &&
                runs.Single(run => run.FontWeight == FontWeight.SemiBold).Text == queryText &&
                string.Concat(runs.Select(run => run.Text)) == hint.Value && Durable(),
                "preflight actual exact hit, owner, rendered highlight, legacy immutable rank receipt, and independent durable transcript/index");
            Console.WriteLine("Native sidebar glob snippet preflight: physical Lint query mounted exact owned result and highlight; rank, source, index and all control hints unchanged.");
            if (row.HintText == legacy && hint.Value == legacy)
                Console.WriteLine("Native sidebar glob snippet OLD red: the actual highlighted assistant caption lost both literal globstars.");
            Require(row.HintText == expected && hint.Value == expected,
                "native frozen sidebar glob snippet red: actual visible assistant caption must preserve both literal globstars");

            // The corrected display is not a new receipt or route: ordinary
            // physical row selection still uses the original ranked Find.
            window.MouseMove(Center(button, window), RawInputModifiers.None);
            window.MouseDown(Center(button, window), MouseButton.Left);
            window.MouseUp(Center(button, window), MouseButton.Left);
            WaitFor(() => vm.ActiveThread?.ThreadId == target.ThreadId && vm.IsThreadFindOpen && !vm.IsThreadFindPending &&
                vm.ActiveThreadFindHit is { IsUser: false, Offset: 0 } found && found.TurnId == targetTurn.TurnId &&
                vm.ThreadFindQuery == queryText && field.Text == queryText,
                "physical row opens exact original ranked assistant Find at the first source occurrence");
            Require(Row(target.ThreadId).Message == ranked[target.ThreadId] && Hint(target.ThreadId).Value == expected && Durable(),
                "the corrected caption retains its own message receipt, query and independent index after navigating");
            Require(field.Focus(), "actual sidebar input can own a new query");
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyTextInput("private-link-needle");
            WaitFor(() => vm.SearchQuery == "private-link-needle" && !vm.IsSearchingMessages && vm.SearchResults.Count == 0,
                "a hidden link destination remains unsearchable through the existing actual sidebar route");
            Require(Durable() && !root.EnumerateFileSystemInfos().Any() &&
                !vm.IsFileViewerVisible && vm.ActiveInspectorFile is null,
                "no source/index/draft changed, no path opened or created, and no provider conversation sent");
            Console.WriteLine("Native sidebar glob snippet accepted: exact visible literal globstars, actual highlight and original Find receipt, source/index and hidden destination unchanged.");

            Button? RowButton(string id) => results.GetVisualDescendants().OfType<Button>().SingleOrDefault(control =>
                control.IsEffectivelyVisible && control.Classes.Contains("searchResult") &&
                control.DataContext is SidebarSearchRow result && result.Row.Thread.ThreadId == id);
            SidebarSearchRow Row(string id) => vm.SearchResults.Single(result => result.Row.Thread.ThreadId == id);
            HighlightedSearchText Hint(string id) => RowButton(id)!.GetVisualDescendants().OfType<HighlightedSearchText>()
                .Single(control => control.IsEffectivelyVisible && control.Classes.Contains("muted"));
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        string[] Sources() => fixtures.Append(home).Select(thread => observer.GetThread(thread.ThreadId)!).SelectMany(thread =>
            thread.Turns.Select(turn => JsonSerializer.Serialize(turn, LiberCodeJsonContext.Default.ChatTurnRecord))).ToArray();
        string[] IndexRows()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT thread_id, content FROM threads_fts ORDER BY thread_id";
            using var reader = command.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read()) rows.Add(reader.GetString(0) + "\n" + reader.GetString(1));
            return rows.ToArray();
        }
        bool Durable() => Sources().SequenceEqual(sourceBefore) && IndexRows().SequenceEqual(indexBefore) &&
            fixtures.All(thread => observer.ReadComposerDraft(thread.ThreadId) == "draft:" + thread.ThreadId) &&
            observer.ReadComposerDraft(home.ThreadId) == "landing draft" && observer.ReadComposerQueue().Count == 0;
    }
}
