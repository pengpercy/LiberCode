using System.Globalization;
using System.Reflection;
using System.Text.Json;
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
    internal static void NativePaletteTriageFrozen524()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const string queryText = "triage";
        const string picksKey = "palette.thread-picks.v1";
        const string project = "fixture";
        using var scratch = new TempInspectorFindDirectory();
        Scenario(humanTouched: true);
        Console.WriteLine("Native palette triage human-touched control: actual mounted pinned, recent human-touched automation, active, settled; stored human prompt and agent wake remain untouched.");
        Scenario(humanTouched: false);
        Console.WriteLine("Native palette triage accepted: exact frozen four titles in pinned, active, settled, untouched automation order with unchanged independent SQLite.");

        void Scenario(bool humanTouched)
        {
            var folder = scratch.Root.CreateSubdirectory(humanTouched ? "human" : "frozen");
            var db = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + project, folder.CreateSubdirectory(project).FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var auto = store.CreateThread(project, project, "Daily triage run", Selection);
            var settled = store.CreateThread(project, project, "Triage older settled", Selection);
            var active = store.CreateThread(project, project, "Triage active", Selection);
            var pinned = store.CreateThread(project, project, "Triage pinned", Selection);
            var now = DateTimeOffset.UtcNow;
            var older = now.AddDays(-2);
            store.AppendTurn(auto.ThreadId, "Scheduled fixture", "Background result", Selection,
                execution: new(Selection, null, null, IsAgentWake: true, Started: true, UserMessageAt: now));
            if (humanTouched)
                store.AppendTurn(auto.ThreadId, "Human fixture", "Human reply", Selection,
                    execution: new(Selection, null, null, UserMessageAt: now));
            var ui = new ThreadUiState(false, false, false, null, false, null, null, null);
            store.WriteThreadUiStates([
                KeyValuePair.Create(auto.ThreadId, ui),
                KeyValuePair.Create(settled.ThreadId, ui with { IsSettled = true, SettledAt = older }),
                KeyValuePair.Create(active.ThreadId, ui),
                KeyValuePair.Create(pinned.ThreadId, ui with { IsPinned = true, SortIndex = 0 })]);
            Stamp(store.GetThread(auto.ThreadId)!, now);
            Stamp(settled with { IsSettled = true }, older);
            Stamp(active, older);
            Stamp(pinned with { IsPinned = true }, older);
            store.WriteComposerDraft(active.ThreadId, "Retain unsent fixture");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var records = new[] { auto, settled, active, pinned }.Select(record =>
                observer.GetThread(record.ThreadId) ?? throw new InvalidOperationException("Missing exact fixture.")).ToArray();
            var actualAuto = records[0]; var actualSettled = records[1];
            var actualActive = records[2]; var actualPinned = records[3];
            var titles = records.ToDictionary(record => record.ThreadId, record => record.Title);
            var payloads = records.ToDictionary(record => record.ThreadId, record => Payload(record.ThreadId));
            var drafts = records.ToDictionary(record => record.ThreadId, record => observer.ReadComposerDraftWriteGuard(record.ThreadId));
            var states = observer.ReadThreadUiStates().OrderBy(pair => pair.Key).ToArray();
            var saved = observer.ReadSetting(picksKey);
            var query = new ThreadSearchQuery(queryText);
            Require(records.Select(record => record.Title).SequenceEqual(["Daily triage run", "Triage older settled", "Triage active", "Triage pinned"]) &&
                records.All(record => record.ProjectId == project && record.ProjectName == project && record.LocalSideChatParentId is null &&
                    record.ImportedConversation is null && record.ForkedFrom is null) &&
                actualAuto.LastActivityAt == now && records.Skip(1).All(record => record.LastActivityAt == older) &&
                !actualAuto.IsPinned && !actualAuto.IsSettled && !actualSettled.IsPinned && actualSettled.IsSettled &&
                !actualActive.IsPinned && !actualActive.IsSettled && actualPinned.IsPinned && !actualPinned.IsSettled &&
                actualAuto.Turns.Count == (humanTouched ? 2 : 1) &&
                actualAuto.Turns[0].Execution is { IsAgentWake: true, Started: true, Status: ThreadStatus.Completed } &&
                (!humanTouched || ComposerPromptHistory.CanRecall(actualAuto.Turns[1])) &&
                ThreadSearchQuery.IsUntouchedAutomation(actualAuto) == !humanTouched &&
                records.Skip(1).All(record => record.Turns.Count == 0 && !ThreadSearchQuery.IsUntouchedAutomation(record)) &&
                records.Select(record => query.ScorePaletteTerm(record.Title)).Distinct().Count() == 1 &&
                query.ScorePaletteTerm(actualAuto.Title) >= 8 && query.ScorePaletteTerm(project) < 0 &&
                observer.ReadPaletteThreadPicks(now).Count == 0 && observer.ReadComposerQueue().Count == 0,
                "exact frozen title-only four-thread equal match tier, two-day activity, pin/settled and genuine inert wake provenance are durable");

            var vm = new MainWindowViewModel(store) { ActiveThread = actualActive };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1280, Height = 880, DataContext = vm };
            Window? palette = null;
            try
            {
                main.Show(); main.Activate(); Pump(160);
                Require(vm.Threads.Count == 4 && vm.ActiveThread?.ThreadId == active.ThreadId &&
                    vm.Threads.Any(record => record.ThreadId == auto.ThreadId &&
                        ThreadSearchQuery.IsUntouchedAutomation(record) == !humanTouched) &&
                    vm.OpenCommandPaletteCommand.CanExecute(null), "actual four-thread local workspace and exact wake ownership mounted");
                var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                vm.OpenCommandPaletteCommand.Execute(null);
                WaitFor(() => paletteField.GetValue(main) is Window { IsVisible: true }, "actual native palette mounted");
                var actual = (Window)paletteField.GetValue(main)!;
                palette = actual;
                var input = actual.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = actual.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                var searching = actual.GetType().GetField("_messageSearch", hidden)!;
                WaitFor(() => input.IsEffectivelyVisible && (input.IsFocused || input.Focus()) && input.IsKeyboardFocusWithin,
                    "actual palette input focused");
                actual.KeyTextInput(queryText);
                WaitFor(() => input.Text == queryText && input.IsKeyboardFocusWithin && searching.GetValue(actual) is null &&
                    Rows().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(titles.Keys) &&
                    Mounted().Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(titles.Keys),
                    "all exact four frozen physical query rows are mounted after message lane settlement");
                var rows = Rows();
                var mounted = Mounted();
                Require(rows.Length == 4 && mounted.SequenceEqual(rows) &&
                    rows.All(row => titles.TryGetValue(row.Id, out var title) && row.Title == title && row.Project == project &&
                        row.Branch == "" && row.Pinned == (row.Id == pinned.ThreadId) && row.Settled == (row.Id == settled.ThreadId)) &&
                    input.IsFocused && Durable(), "actual mounted rows have exact identities, titles, local metadata, lifecycle and unchanged durable owner");
                var expected = humanTouched
                    ? new[] { pinned.ThreadId, auto.ThreadId, active.ThreadId, settled.ThreadId }
                    : new[] { pinned.ThreadId, active.ThreadId, settled.ThreadId, auto.ThreadId };
                var order = rows.Select(row => row.Id).ToArray();
                Console.WriteLine($"Native palette triage {(humanTouched ? "human" : "frozen")} actual mounted order: {string.Join(" | ", rows.Select(row => row.Title))}");
                if (!humanTouched && order.SequenceEqual([pinned.ThreadId, auto.ThreadId, active.ThreadId, settled.ThreadId]))
                    Console.WriteLine("Native palette triage actual mismatch: exact frozen untouched automation wrongly remains ahead of active and settled despite prior human-touched control.");
                Require(order.SequenceEqual(expected), "native frozen palette triage order: pinned first, then ordinary active and settled, untouched automation last; human-touched control retains recent order");
                Require(Durable(), "physical palette query leaves all exact durable records, drafts and picks unchanged");

                (string? Id, string? Title, string? Project, string? Branch, bool Pinned, bool Settled) Data(object? item) =>
                    (item?.GetType().GetProperty("ThreadId", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("Label", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("Keywords", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("BranchTerm", members)?.GetValue(item) as string,
                     item?.GetType().GetProperty("IsPinned", members)?.GetValue(item) is true,
                     item?.GetType().GetProperty("IsSettled", members)?.GetValue(item) is true);
                (string Id, string Title, string Project, string Branch, bool Pinned, bool Settled)[] Rows() => results.Items.Cast<object>().Select(Data)
                    .Where(row => row.Id is not null && row.Title is not null && row.Project is not null)
                    .Select(row => (row.Id!, row.Title!, row.Project!, row.Branch ?? "", row.Pinned, row.Settled)).ToArray();
                (string Id, string Title, string Project, string Branch, bool Pinned, bool Settled)[] Mounted() =>
                    results.GetVisualDescendants().OfType<ListBoxItem>()
                    .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0)
                    .Select(row => (Data: Data(row.DataContext), Y: row.TranslatePoint(default, actual)?.Y))
                    .Where(row => row.Y is not null && row.Data.Id is not null && row.Data.Title is not null && row.Data.Project is not null)
                    .OrderBy(row => row.Y).Select(row => (row.Data.Id!, row.Data.Title!, row.Data.Project!, row.Data.Branch ?? "", row.Data.Pinned, row.Data.Settled)).ToArray();
            }
            finally
            {
                if (palette?.IsVisible == true) palette.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            string Payload(string id) => JsonSerializer.Serialize(observer.GetThread(id), LiberCodeJsonContext.Default.ThreadRecord);
            bool Durable() => vm.ActiveThread?.ThreadId == active.ThreadId && observer.ListThreads().Count == 4 &&
                payloads.All(pair => Payload(pair.Key) == pair.Value &&
                    observer.ReadComposerDraftWriteGuard(pair.Key) == drafts[pair.Key]) &&
                observer.ReadThreadUiStates().OrderBy(pair => pair.Key).SequenceEqual(states) &&
                observer.ReadSetting(picksKey) == saved && observer.ReadComposerQueue().Count == 0;
            void Stamp(ThreadRecord record, DateTimeOffset at)
            {
                using var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
                sql.Open();
                using var command = sql.CreateCommand();
                command.CommandText = "UPDATE threads SET updated_at=$time, is_pinned=$pinned, is_settled=$settled, payload_json=$payload WHERE thread_id=$id;";
                command.Parameters.AddWithValue("$time", at.ToString("O", CultureInfo.InvariantCulture));
                command.Parameters.AddWithValue("$pinned", record.IsPinned ? 1 : 0);
                command.Parameters.AddWithValue("$settled", record.IsSettled ? 1 : 0);
                command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(record with { LastActivityAt = at }, LiberCodeJsonContext.Default.ThreadRecord));
                command.Parameters.AddWithValue("$id", record.ThreadId);
                Require(command.ExecuteNonQuery() == 1, "exact synthetic activity timestamp stored");
            }
        }
    }
}
