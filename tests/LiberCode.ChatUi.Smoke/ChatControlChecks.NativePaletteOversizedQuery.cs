using System.Collections;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteOversizedQuery()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "palette-overflow-fixture", draft = "Exact local unsent draft";
        var typed = new string('a', ThreadSearchQuery.MaximumLength);
        var rawLong = new string('a', 4500) + "b";
        var frozenTitle = string.Concat(Enumerable.Repeat("a'a ", 3000)) + "end";
        var directory = Directory.CreateTempSubdirectory("lc-palette-overflow-");
        try
        {
            var path = Path.Combine(directory.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, directory.CreateSubdirectory("checkout").FullName);
            var home = store.CreateThread(project, "Fixture", "Independent owner", Selection);
            var title = store.CreateThread(project, "Fixture", frozenTitle, Selection);
            var body = store.CreateThread(project, "Fixture", "Body witness", Selection);
            var turn = store.AppendTurn(body.ThreadId, typed, "reply", Selection);
            store.WriteComposerDraft(home.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var bodyRecord = observer.GetThread(body.ThreadId)!;
            Require(bodyRecord.Turns.Count == 1 && bodyRecord.Turns[0].TurnId == turn.TurnId &&
                observer.GetThread(title.ThreadId)?.Title == frozenTitle,
                "exact persisted frozen title and exact 200-character body witness");
            var workspace = new MainWindowViewModel(store) { ActiveThread = home };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var main = new MainWindow { DataContext = workspace, Width = 1100, Height = 740 };
            Window? palette = null;
            try
            {
                main.Show(); main.Activate(); Pump(130);
                Require(workspace.OpenCommandPaletteCommand.CanExecute(null), "native command palette can open");
                var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                workspace.OpenCommandPaletteCommand.Execute(null);
                WaitFor(() => paletteField.GetValue(main) is Window { IsVisible: true }, "actual palette mounts");
                var actual = (Window)paletteField.GetValue(main)!;
                palette = actual;
                var input = actual.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = actual.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                var searching = actual.GetType().GetField("_messageSearch", hidden)!;
                WaitFor(() => input.IsEffectivelyVisible && (input.IsFocused || input.Focus()), "physical query field owns input");
                input.SelectAll();
                actual.KeyTextInput(typed);
                WaitFor(() => input.Text == typed && input.CaretIndex == typed.Length && ExactRows(),
                    "valid exact 200-character input produces title and actual asynchronous transcript rows");
                Require(Immutable(), "valid query has not opened any conversation or modified drafts");
                Console.WriteLine("Native palette oversized preflight: actual exact 200-character query returns frozen joined title and distinct asynchronous body hit, persisted owner unchanged.");

                var ordinaryLong = new ThreadSearchQuery(rawLong);
                var score = ordinaryLong.ScorePaletteTerm(frozenTitle);
                var directRows = DirectRank(ordinaryLong, frozenTitle);
                var directBodies = ordinaryLong.RankPaletteMessages([bodyRecord]);
                actual.KeyTextInput("b");
                Pump(260);
                if (score == 3 && directRows.SequenceEqual([frozenTitle]) &&
                    directBodies.SingleOrDefault().Thread?.ThreadId == body.ThreadId &&
                    (input.Text == typed || input.Text == typed + "b") && ExactRows() && Immutable())
                    Console.WriteLine("Native palette oversized old outcome: direct original trailing b lost to ordinary score3, physical overflow still shows clipped-prefix matching title and body.");

                Require(score == -1 && directRows.Length == 0 && directBodies.Count == 0 &&
                    input.Text == typed + "b" && results.Items.Count == 0 && results.SelectedIndex == -1,
                    "native palette oversized red: reject the original overlong query and the physical overflow instead of finding its clipped prefix");
                Require(searching.GetValue(actual) is null && input.IsFocused && Immutable() &&
                    actual.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                        block.Text is "搜索词过长（最多 200 字符）。" or "Search is too long (200 characters maximum)."),
                    "actual overflow retires prior message search, presents localized feedback, and cannot open a row");
                Require(ordinaryLong.PalettePickKey.Length == 0 &&
                    !ordinaryLong.IsPaletteWholeName(typed) &&
                    ordinaryLong.PaletteHighlightSpans(frozenTitle).Count == 0 &&
                    ordinaryLong.ScorePaletteThreadFields(frozenTitle, "", "") == -1 &&
                    typeof(ThreadSearchQuery).GetProperty("CanUsePaletteTitleTypo")!.GetValue(ordinaryLong) is false &&
                    typeof(ThreadSearchQuery).GetProperty("IsPaletteQueryWithinLimit")!.GetValue(ordinaryLong) is false &&
                    ordinaryLong.CanSearchMessages && ordinaryLong.FindMessages(bodyRecord).Any(hit => hit.TurnId == turn.TurnId),
                    "all palette-only clipped admission paths are refused while shared/sidebar message semantics remain unchanged");
                Console.WriteLine("Native palette oversized guard: exact raw and overflow sentinel refuse metadata, asynchronous body, weak pick and highlight; shared sidebar matcher unchanged.");

                actual.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                actual.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                WaitFor(() => input.Text == typed && ExactRows(), "one actual Backspace restores valid length and exact old rows");
                Require(Immutable(), "restored query remains read-only");

                // Start a fresh valid asynchronous body search and enter the
                // overflow before its 120ms work delay, not just after results.
                input.SelectAll(); actual.KeyTextInput(typed[..^1]);
                actual.KeyTextInput("a");
                Require(input.Text == typed && searching.GetValue(actual) is CancellationTokenSource,
                    "fresh valid bound has an actual outstanding asynchronous message search");
                var pending = (CancellationTokenSource)searching.GetValue(actual)!;
                Require(!pending.IsCancellationRequested, "outstanding exact search is live before overflow");
                actual.KeyTextInput("b");
                Pump(260);
                Require(input.Text == typed + "b" && pending.IsCancellationRequested &&
                    searching.GetValue(actual) is null && results.Items.Count == 0 && results.SelectedIndex == -1 && Immutable(),
                    "overflow cancels in-flight valid body search and suppresses any late stale result");
                actual.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                actual.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                WaitFor(() => input.Text == typed && ExactRows(), "normal bound recovers again after cancellation");
                Console.WriteLine("Native palette oversized cancellation: real pending body search canceled, no stale result, valid bound recovers.");
                Console.WriteLine("Native palette oversized accepted: direct frozen oversized refusal, physical overflow disables title and body, Backspace restores exact bound.");
                bool ExactRows()
                {
                    const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var rows = results.Items.Cast<object>().Select(value =>
                        (Id: value.GetType().GetProperty("ThreadId", members)?.GetValue(value) as string,
                         IsBody: value.GetType().GetProperty("MessageRank", members)?.GetValue(value) is not null)).ToArray();
                    return rows.Length == 2 && rows.SequenceEqual([(title.ThreadId, false), (body.ThreadId, true)]);
                }
                bool Immutable() => workspace.ActiveThread?.ThreadId == home.ThreadId &&
                    observer.ReadComposerDraft(home.ThreadId) == draft && observer.ReadComposerQueue().Count == 0 &&
                    observer.ReadSetting("palette.thread-picks.v1") is null && observer.ListThreads().Count == 3 &&
                    observer.GetThread(title.ThreadId)?.Title == frozenTitle &&
                    observer.GetThread(body.ThreadId)?.Turns.SingleOrDefault() is { } saved &&
                    saved.TurnId == turn.TurnId && saved.UserMessage == typed && saved.AssistantMarkdown == "reply";
            }
            finally
            {
                if (palette?.IsVisible == true) palette.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { directory.Delete(recursive: true); }

        static string[] DirectRank(ThreadSearchQuery query, string source)
        {
            var assembly = typeof(MainWindow).Assembly;
            const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var palette = assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", throwOnError: true)!;
            var item = assembly.GetType("LiberCode.Views.WorkspacePaletteItem", throwOnError: true)!;
            var ctor = item.GetConstructor(members, null,
                [typeof(string), typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>),
                 typeof(string), typeof(int), typeof(DateTimeOffset?), typeof(bool), typeof(bool)], null)!;
            var rank = palette.GetMethod("RankItems", BindingFlags.Static | BindingFlags.NonPublic, null,
                [typeof(IEnumerable<>).MakeGenericType(item), typeof(ThreadSearchQuery)], null)!;
            var value = ctor.Invoke([source, "", "", null, (Action)(() => throw new InvalidOperationException("rank executes an action")),
                (Func<bool>)(() => true), null, 1, null, false, false]);
            item.GetProperty("ThreadId", members)!.SetValue(value, "fixture-title");
            var array = Array.CreateInstance(item, 1);
            array.SetValue(value, 0);
            var returned = ((IEnumerable)rank.Invoke(null, [array, query])!).Cast<object>().ToArray();
            Require(returned.All(entry => ReferenceEquals(entry, value)), "direct production rank returns original catalog object only");
            return returned.Select(entry => (string)item.GetProperty("Label", members)!.GetValue(entry)!).ToArray();
        }
    }
}
