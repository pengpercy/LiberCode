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
    internal static void NativeSidebarNumericSnippetFrozen816()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "sidebar-numeric-snippet";
        const string queryText = "slow";
        const string frozen = "Is `2**10` or 2 ** 10 slow, **really**?";
        const string expected = "Is 2**10 or 2 ** 10 slow, really?";
        const string legacy = "Is 210 or 2 10 slow, really?";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("checkout");
        var db = Path.Combine(fixture.Root.FullName, "workspace.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var home = store.CreateThread(project, "Local", "Landing", Selection);
        var target = store.CreateThread(project, "Local", "Numeric comparison", Selection);
        var emphasis = store.CreateThread(project, "Local", "Emphasis", Selection);
        var link = store.CreateThread(project, "Local", "Reference destination", Selection);
        var citation = store.CreateThread(project, "Local", "Citation", Selection);
        var peer = store.CreateThread(project, "Local", "Other comparison", Selection);
        var mixed = store.CreateThread(project, "Local", "Mixed emphasis", Selection);
        var user = store.CreateThread(project, "Local", "Authored", Selection);
        var work = store.CreateThread(project, "Local", "Final record", Selection);
        var execution = new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Completed,
            Started: true, ProviderCompletedAt: DateTimeOffset.UtcNow);
        ChatTurnRecord Add(ThreadRecord thread, string text, string prompt = "Saved prompt", TurnWorkLog? log = null) =>
            store.AppendTurn(thread.ThreadId, prompt, text, Selection, execution: execution, workLog: log);
        var targetTurn = Add(target, frozen);
        Add(emphasis, "Plain **bold** and `code` slow");
        Add(link, "slow [visible](https://hidden-link.invalid/private-link-needle)");
        Add(citation, "slow :codex-file-citation{path=\"file:///offline-hidden/citationneedle.md\"}");
        Add(peer, "Is `2**10` or 3 ** 10 slow, **really**?"); // mismatched numeric operands
        Add(mixed, "Is `2**10` or 2 ** 10 slow, **really** and **bold**?");
        Add(user, "Unrelated settled answer", frozen);
        Add(work, frozen, log: new("00:00", 1000, [], "slow **settled** only"));
        var glob = store.CreateThread(project, "Local", "Glob reference", Selection);
        Add(glob, "slow `src/**/*.ts` and **/*.tsx files");
        var fixtures = new[] { target, emphasis, link, citation, peer, mixed, user, work, glob };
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
            query.HighlightSpans(legacy).SequenceEqual([new SearchSpan(15, 4)]) &&
            ranked[emphasis.ThreadId].Snippet == "Plain bold and code slow" &&
            ranked[link.ThreadId].Snippet == "slow visible" &&
            ranked[work.ThreadId].Snippet == "slow settled only" && ranked[user.ThreadId].IsUser,
            "the actual durable search retains legacy ranked receipt and the exact original numeric snippet and controls");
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
            var controls = fixtures.Where(thread => thread.ThreadId != target.ThreadId && thread.ThreadId != glob.ThreadId).ToArray();
            if (!controls.All(thread => Row(thread.ThreadId).Message == ranked[thread.ThreadId] &&
                Row(thread.ThreadId).HintText == ranked[thread.ThreadId].Snippet &&
                Hint(thread.ThreadId).Value == ranked[thread.ThreadId].Snippet))
            {
                foreach (var thread in fixtures)
                {
                    var actual = Row(thread.ThreadId);
                    var recorded = ranked[thread.ThreadId];
                    var mounted = Hint(thread.ThreadId);
                    Console.WriteLine($"Native sidebar numeric diagnostic [{thread.Title}]: messageEqual={actual.Message == recorded}, actualIsUser={actual.Message?.IsUser}, expectedIsUser={recorded.IsUser}, turnEqual={actual.Message?.TurnId == recorded.TurnId}, actualQuality={actual.Message?.Quality}, expectedQuality={recorded.Quality}, attachmentEqual={actual.Message?.AttachmentIndex == recorded.AttachmentIndex}, occurrenceEqual={actual.Message?.RankedPlainOccurrence == recorded.RankedPlainOccurrence}, hintEqual={actual.HintText == recorded.Snippet}, valueEqual={mounted.Value == recorded.Snippet}, mountedOwner={ReferenceEquals(mounted.DataContext, actual)}, visible={mounted.IsEffectivelyVisible}");
                    Console.WriteLine($"Native sidebar numeric diagnostic [{thread.Title}] actualMessage={JsonSerializer.Serialize(actual.Message?.Snippet)}, actualHint={JsonSerializer.Serialize(actual.HintText)}, mountedValue={JsonSerializer.Serialize(mounted.Value)}, expectedMessage={JsonSerializer.Serialize(recorded.Snippet)}");
                    var actualTurn = actual.Row.Thread.Turns.SingleOrDefault(saved => saved.TurnId == actual.Message?.TurnId);
                    var durableTurn = observer.GetThread(thread.ThreadId)!.Turns.SingleOrDefault(saved => saved.TurnId == recorded.TurnId);
                    Console.WriteLine($"Native sidebar numeric diagnostic [{thread.Title}] sourceEqual={actualTurn is not null && durableTurn is not null && JsonSerializer.Serialize(actualTurn, LiberCodeJsonContext.Default.ChatTurnRecord) == JsonSerializer.Serialize(durableTurn, LiberCodeJsonContext.Default.ChatTurnRecord)}, actualUser={JsonSerializer.Serialize(actualTurn?.UserMessage)}, actualAssistant={JsonSerializer.Serialize(actualTurn?.AssistantMarkdown)}, actualWorkFinal={JsonSerializer.Serialize(actualTurn?.WorkLog?.FinalMarkdown)}");
                }
            }
            Require(controls.All(thread => Row(thread.ThreadId).Message == ranked[thread.ThreadId] &&
                Row(thread.ThreadId).HintText == ranked[thread.ThreadId].Snippet &&
                Hint(thread.ThreadId).Value == ranked[thread.ThreadId].Snippet),
                "ordinary emphasis/link/citation, mismatched numeric and excess markup, user prompt and final work-log display remain on existing ranked route");
            Require(Row(glob.ThreadId).Message == ranked[glob.ThreadId] &&
                Row(glob.ThreadId).HintText == "slow src/**/*.ts and **/*.tsx files" &&
                Hint(glob.ThreadId).Value == "slow src/**/*.ts and **/*.tsx files",
                "the existing accepted globstar caption and original rank receipt remain unchanged");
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
                (hint.Value == legacy && spans.SequenceEqual([new SearchSpan(15, 4)]) ||
                    hint.Value == expected && spans.SequenceEqual([new SearchSpan(20, 4)])) && runs.Count(run => run.FontWeight == FontWeight.SemiBold) == 1 &&
                runs.Single(run => run.FontWeight == FontWeight.SemiBold).Text == queryText &&
                string.Concat(runs.Select(run => run.Text)) == hint.Value && Durable(),
                "preflight actual exact hit, owner, rendered highlight, legacy immutable rank receipt, and independent durable transcript/index");
            Console.WriteLine("Native sidebar numeric snippet preflight: physical slow query mounted exact owned result and highlight; rank, source, index and all control hints unchanged.");
            if (row.HintText == legacy && hint.Value == legacy)
                Console.WriteLine("Native sidebar numeric snippet OLD red: the actual highlighted assistant caption lost numeric literal stars.");
            Require(row.HintText == expected && hint.Value == expected,
                "native frozen sidebar numeric snippet red: actual visible assistant caption must preserve both literal numeric operators");

            // The corrected display is not a new receipt or route: ordinary
            // physical row selection still uses the original ranked Find.
            window.MouseMove(Center(button, window), RawInputModifiers.None);
            window.MouseDown(Center(button, window), MouseButton.Left);
            window.MouseUp(Center(button, window), MouseButton.Left);
            WaitFor(() => vm.ActiveThread?.ThreadId == target.ThreadId && vm.IsThreadFindOpen && !vm.IsThreadFindPending &&
                vm.ActiveThreadFindHit is { IsUser: false, Offset: 20 } found && found.TurnId == targetTurn.TurnId &&
                vm.ThreadFindQuery == queryText && field.Text == queryText,
                "physical row opens exact original ranked assistant Find at the unique corrected logical source projection offset");
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            WaitFor(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(candidateBody =>
                candidateBody.IsEffectivelyVisible && candidateBody.Name == "SettledAssistantMessage" && candidateBody.SourceText == frozen &&
                candidateBody.Turn?.Record.TurnId == targetTurn.TurnId &&
                candidateBody.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    block.IsEffectivelyVisible && block.Classes.Contains("markdownProse") && block.FindQuery == queryText)),
                "the exact selected assistant paragraph mounts the actual original Find query");
            var body = timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(control =>
                control.IsEffectivelyVisible && control.Name == "SettledAssistantMessage" &&
                control.SourceText == frozen && control.Turn?.Record.TurnId == targetTurn.TurnId);
            var paragraph = body.GetVisualDescendants().OfType<FindTextBlock>().Single(control =>
                control.IsEffectivelyVisible && control.Classes.Contains("markdownProse"));
            var visibleText = typeof(FindTextBlock).GetMethod("VisibleMarkdownCellText", hidden)!;
            var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
            var actualSpans = ((int Offset, int Length)[])findSpans.Invoke(paragraph, null)!;
            Require((string)visibleText.Invoke(paragraph, null)! == expected &&
                actualSpans.SequenceEqual([(16, 4)]) &&
                paragraph.TextLayout.HitTestTextRange(16, 4).Any(rect => rect.Width > 0 && rect.Height > 0) &&
                body.GetVisualDescendants().OfType<SelectableTextBlock>().Any(control =>
                    control.IsEffectivelyVisible && control.Classes.Contains("markdownInlineCodeText") && control.Text == "2**10") &&
                paragraph.Inlines!.OfType<Run>().Where(run => run.FontWeight == FontWeight.SemiBold)
                    .Select(run => run.Text).Contains("really"),
                "actual rendered Find glyph range uses the existing one-slot code pill and the exact visible numeric source");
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
            Console.WriteLine("Native sidebar numeric snippet accepted: exact visible numeric operators, actual highlight and original Find receipt, source/index and hidden destination unchanged.");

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
