using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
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
    // Frozen assistantStreaming.test.ts:188; native display-only bounded
    // paragraph/fence/idle slice, not provider/server message suppression.
    internal static void NativeParagraphResponseStreaming()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "paragraph-streaming-fixture";
        const string key = "client.composer.paragraphResponseStreaming";
        const string preference = "按段展示流式回复";
        const string frozen = "A\n\n```ts\nx()";
        const string finishedFence = "A\n\n```ts\nx()\n```\n\nB";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var db = Path.Combine(fixture.Root.FullName, "workspace.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSettings([("project.location:" + project, checkout), ("providers.enableUpdateChecks", "false"),
            ("providers.configured", "[]")]);
        var owner = store.CreateThread(project, "Fixture", "Paragraph stream", Selection);
        var peer = store.CreateThread(project, "Fixture", "Separate reading owner", Selection);
        store.AppendTurn(peer.ThreadId, "Peer question", "Peer settled literal response.", Selection,
            execution: new(Selection, null, null));
        store.WriteComposerDraft(owner.ThreadId, "Independent unsent draft");
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var original = observer.GetThread(owner.ThreadId)!;
        var peerOriginal = observer.GetThread(peer.ThreadId)!;
        using var sql = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString);
        sql.Open();
        string[] Raw()
        {
            var result = new List<string>();
            foreach (var statement in new[]
            {
                "SELECT thread_id,payload_json,updated_at FROM threads ORDER BY thread_id;",
                "SELECT thread_id,body,reply_turn_id,attachments_json FROM composer_drafts ORDER BY thread_id;",
                "SELECT prompt_id,thread_id,queue_order,claimed,payload_json FROM composer_queue ORDER BY prompt_id;",
                "SELECT prompt_id,thread_id,turn_id FROM composer_queue_receipts ORDER BY prompt_id;"
            })
            {
                using var cmd = sql.CreateCommand();
                cmd.CommandText = statement;
                using var reader = cmd.ExecuteReader();
                result.Add(statement);
                while (reader.Read())
                    result.Add(JsonSerializer.Serialize(Enumerable.Range(0, reader.FieldCount)
                        .Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i).ToString()).ToArray()));
            }
            return result.ToArray();
        }
        var originalRaw = Raw();
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        // Existing inert production presentation fixture: no provider invocation.
        var localProvider = new ProviderInstanceInfo(Selection.InstanceId, Selection.Driver, "Local fixture", "", true, true,
            [new(Selection.ModelId, "Fixture model", Selection.Driver, [], "")],
            new ProviderConfiguration(BinaryPath: Path.Combine(fixture.Root.FullName, "not-a-provider")));
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { localProvider });
        vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == owner.ThreadId);
        var active = vm.ActiveThread!;
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 940, Height = 700, Content = timeline };
        var settings = new SettingsWindow { Width = 940, Height = 760, DataContext = vm.Settings };
        var prepare = typeof(MainWindowViewModel).GetMethod("CreateProviderTimelinePresentation", hidden)!;
        var snapshot = typeof(MainWindowViewModel).GetMethod("SnapshotComposer", hidden)!;
        var apply = typeof(ChatTurnViewModel).GetMethod("ApplyKeyedReply", hidden)!;
        var finish = typeof(ChatTurnViewModel).GetMethod("FinishWorkLog", hidden)!;
        var complete = typeof(ChatTurnViewModel).GetMethod("Complete", hidden)!;
        ChatTurnViewModel Make(string id)
        {
            var row = new ChatTurnRecord(id, "Synthetic local question", "", "Fixture", "Offline", "", Time, [], [],
                Execution: new(Selection, null, null, Started: true));
            var submission = (ComposerSubmission)snapshot.Invoke(vm, [row.UserMessage, Selection])!;
            return (ChatTurnViewModel)prepare.Invoke(vm, [row, active, original, submission, false])!;
        }
        void Update(ChatTurnViewModel model, string raw) => apply.Invoke(model, ["literal-item", raw, true]);
        MarkdownBody Body(ChatTurnViewModel model)
        {
            WaitFor(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                body.Name == "StreamingAssistantMessage" && body.IsEffectivelyVisible && ReferenceEquals(body.Turn, model)),
                "exact live model mounts its actual streaming surface");
            return timeline.GetVisualDescendants().OfType<MarkdownBody>().Single(body =>
                body.Name == "StreamingAssistantMessage" && body.IsEffectivelyVisible && ReferenceEquals(body.Turn, model));
        }
        bool Untouched() => Raw().SequenceEqual(originalRaw) && observer.GetThread(owner.ThreadId)!.Turns.Count == original.Turns.Count &&
            observer.GetThread(peer.ThreadId)!.Turns.Select(turn => (turn.TurnId, turn.AssistantMarkdown))
                .SequenceEqual(peerOriginal.Turns.Select(turn => (turn.TurnId, turn.AssistantMarkdown))) &&
            observer.ReadComposerDraft(owner.ThreadId) == "Independent unsent draft" &&
            observer.ReadComposerQueue().Count == 0 && observer.ReadProviderStartup(owner.ThreadId) is null;
        try
        {
            window.Show(); window.Activate();
            var ordinary = Make("ordinary-default");
            vm.ActiveTurns.Add(ordinary);
            WaitFor(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                body.Name == "StreamingAssistantMessage" && body.IsEffectivelyVisible && ReferenceEquals(body.Turn, ordinary)),
                "actual default ordinary local streaming surface mounted");
            Update(ordinary, frozen);
            WaitFor(() => CodeVisible(Body(ordinary)), "actual default unfinished code contents are drawn");
            Require(Body(ordinary).SourceText == frozen && ordinary.StreamingText == frozen &&
                observer.ReadSetting(key) is null or "false" && Untouched(),
                "default native stream immediately displays exact raw frozen snapshot");
            Require(typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!.GetValue(vm) is
                    ProjectOption { IsRemote: false, IsArchived: false } &&
                vm.ActiveThread?.ThreadId == owner.ThreadId && active.ProjectId == project,
                "ordinary selected same local project owns production presentation");
            Console.WriteLine("Native paragraph streaming preflight: default raw live rendering and exact inert local route established.");

            ordinary.IsLive = false;
            vm.ActiveTurns.Remove(ordinary);
            vm.Settings.OpenPage("Chat");
            settings.Show();
            Pump(250);
            var toggle = settings.GetVisualDescendants().OfType<ToggleSwitch>()
                .SingleOrDefault(control => control.DataContext is SettingRowViewModel { Name: preference });
            if (toggle is not null)
            {
                toggle.BringIntoView(); Pump(120);
                var hit = settings.InputHitTest(Center(toggle, settings)) as Visual;
                Require(toggle is { IsChecked: false, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
                    hit is not null && (ReferenceEquals(toggle, hit) || toggle.IsVisualAncestorOf(hit)),
                    "actual default-off streaming preference owns its physical control hit");
                Click(settings, toggle, 80);
                Require(toggle.IsChecked == true && observer.ReadSetting(key) == "true",
                    "actual opt-in click persists exact device-only setting");
            }
            settings.Close(); window.Activate();
            var live = Make("paragraph-opted-in");
            vm.ActiveTurns.Add(live);
            var body = Body(live);
            var sinceHeld = Stopwatch.StartNew();
            Update(live, frozen);
            Pump(20);
            var visible = body.SourceText;
            if (toggle is null && visible == frozen && live.StreamingText == frozen && CodeVisible(body))
                Console.WriteLine("Native paragraph streaming OLD red: raw unfinished fence rendered immediately with no paragraph preference.");
            Require(visible == "A\n\n" && live.StreamingText == frozen && toggle is not null &&
                !CodeVisible(body) && body.GetVisualDescendants().OfType<FindTextBlock>()
                    .Any(item => item.IsEffectivelyVisible && LiteralText(item) == "A") && Untouched(),
                "opted-in exact unfinished fence must hold only the presentation tail, never raw or durable text");
            Console.WriteLine("Native paragraph streaming held: actual native mounted prefix excludes unfinished frozen fence; raw source unchanged.");
            vm.OpenThreadFindCommand.Execute(null);
            var query = timeline.FindControl<TextBox>("ThreadFindField")!;
            query.Text = "x()";
            WaitFor(() => vm.HasNoThreadFindMatches && !vm.IsThreadFindPending,
                "actual Find does not claim a match in the currently held raw suffix");
            Require(sinceHeld.ElapsedMilliseconds < 800 && body.SourceText == "A\n\n" &&
                query.IsAttachedToVisualTree() && query.IsEffectivelyVisible && query.IsFocused &&
                vm.ThreadFindCount == "0/0", "a genuine pre-idle mounted focused Find result excludes the not-yet-presented code");
            RunTimerLoop();
            WaitFor(() => Body(live).SourceText == frozen && live.StreamingText == frozen && CodeVisible(Body(live)),
                "actual native dispatcher idle reveals complete held snapshot and attached code contents");
            WaitFor(() => vm.HasThreadFindMatches && !vm.IsThreadFindPending,
                "actual Find indexes the currently presented idle-delivered code");
            Require(vm.ThreadFindCount == "1/1" && Body(live).FindQuery == "x()", "actual Find counts the exact displayed code once");
            vm.CloseThreadFindCommand.Execute(null); Pump(70);
            // The frozen later completed fence arrives beyond the 400ms
            // delivery interval, measured from the already observed idle.
            Thread.Sleep(420);
            Update(live, finishedFence);
            Require(body.SourceText == "A\n\n```ts\nx()\n```\n\n" && live.StreamingText == finishedFence,
                "completed fence boundary immediately displays before the new incomplete tail");
            RunTimerLoop();
            Require(Body(live).SourceText == finishedFence && live.StreamingText == finishedFence,
                "actual later completed fence and following tail settle exactly");

            // A fresh admitted tail holds additional text without rebuilding the
            // real currently selected native block. Later idle reveals new text.
            live.IsLive = false;
            vm.ActiveTurns.Remove(live);
            var unsupported = Make("paragraph-unsupported");
            vm.ActiveTurns.Add(unsupported);
            var unsupportedBody = Body(unsupported);
            const string table = "Intro.\n\n| a | b |\n|---|---|\n| 1 |";
            Update(unsupported, table);
            Require(unsupportedBody.SourceText == table && unsupported.StreamingText == table,
                "unsupported table syntax deliberately stays immediate rather than approximating frozen table boundaries");
            unsupported.IsLive = false;
            vm.ActiveTurns.Remove(unsupported);
            var selection = Make("paragraph-selection");
            vm.ActiveTurns.Add(selection);
            body = Body(selection);
            const string prefix = "First paragraph\n\n";
            const string pendingOne = prefix + "Pending second";
            const string pendingTwo = prefix + "Pending second grows";
            var sinceSelectionHeld = Stopwatch.StartNew();
            Update(selection, pendingOne);
            Pump(30);
            var block = body.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(item => item.IsEffectivelyVisible && LiteralText(item) == "First paragraph");
            var start = At(block, 0);
            var end = At(block, 5);
            window.MouseMove(start);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            Pump(20);
            Require(block.IsFocused && block.SelectedText == "First", "actual native pointer drag selected only the visible paragraph");
            Require(sinceSelectionHeld.ElapsedMilliseconds < 800 && body.SourceText == prefix,
                "real pointer selection occurred before the first idle delivery");
            var sinceCopyHeld = Stopwatch.StartNew();
            Update(selection, pendingTwo);
            Require(ReferenceEquals(block, body.GetVisualDescendants().OfType<FindTextBlock>()
                    .Single(item => item.IsEffectivelyVisible && LiteralText(item) == "First paragraph")) &&
                block.IsFocused && block.SelectedText == "First" && body.SourceText == prefix && selection.StreamingText == pendingTwo,
                "held raw delta causes no native rebuild or selection retirement");
            var clipboard = window.Clipboard!;
            var copyModifier = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(k => k.Key == Key.C)
                .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            clipboard.SetTextAsync("before fixture copy").GetAwaiter().GetResult();
            window.KeyPress(Key.C, copyModifier, PhysicalKey.C, null);
            window.KeyRelease(Key.C, copyModifier, PhysicalKey.C, null);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "First" &&
                sinceCopyHeld.ElapsedMilliseconds < 800 && body.SourceText == prefix &&
                ReferenceEquals(block, body.GetVisualDescendants().OfType<FindTextBlock>()
                    .Single(item => item.IsEffectivelyVisible && LiteralText(item) == "First paragraph")) &&
                block.IsFocused && block.SelectedText == "First" && selection.StreamingText == pendingTwo,
                "actual pre-idle copy reads the selected visible prefix, never the held suffix");
            RunTimerLoop();
            Require(Body(selection).SourceText == pendingTwo && selection.StreamingText == pendingTwo,
                "superseded held snapshot cannot win over the latest raw tail");

            const string final = pendingTwo + " and final.";
            Update(selection, final);
            Require(body.SourceText == pendingTwo && selection.StreamingText == final, "new pending tail still retained raw");
            var work = (TurnWorkLog)finish.Invoke(selection, [DateTimeOffset.UtcNow, (long?)null])!;
            Require(work.FinalMarkdown == final, "real native work-log preparation preserves full raw assistant text before idle");
            var record = selection.Record with { AssistantMarkdown = final, WorkLog = work };
            complete.Invoke(selection, [record]);
            WaitFor(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(item =>
                item.Name == "SettledAssistantMessage" && item.IsEffectivelyVisible &&
                ReferenceEquals(item.Turn, selection) && item.SourceText == final),
                "actual final surface immediately renders the complete raw settled reply");
            RunTimerLoop();
            Require(!selection.IsLive && selection.Record.WorkLog?.FinalMarkdown == final &&
                timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(item =>
                    item.Name == "SettledAssistantMessage" && item.IsEffectivelyVisible &&
                    ReferenceEquals(item.Turn, selection) && item.SourceText == final),
                "retired idle cannot replace final exact settled presentation");
            Console.WriteLine("Native paragraph streaming idle/final: actual dispatcher, superseded raw snapshot, pointer copy, Find and exact settled final pass.");

            vm.ActiveTurns.Remove(selection);
            var departed = Make("paragraph-departed");
            vm.ActiveTurns.Add(departed);
            body = Body(departed);
            Update(departed, pendingOne);
            Require(body.SourceText == prefix && departed.StreamingText == pendingOne, "departure begins with a genuinely held raw tail");
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == peer.ThreadId);
            WaitFor(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(item =>
                item.Name == "SettledAssistantMessage" && item.IsEffectivelyVisible && item.SourceText == "Peer settled literal response."),
                "actual peer route mounts its distinct settled source");
            RunTimerLoop();
            Require(vm.ActiveThread?.ThreadId == peer.ThreadId &&
                !timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(item =>
                    item.IsEffectivelyVisible && ReferenceEquals(item.Turn, departed)) &&
                timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(item =>
                    item.Name == "SettledAssistantMessage" && item.IsEffectivelyVisible && item.SourceText == "Peer settled literal response.") &&
                Untouched(),
                "old held owner cannot change the real peer surface, independent draft, transcript, queue or startup receipt");
            departed.IsLive = false;
            Require(ComposerPreferences.Read(observer.ReadSetting).StorageEntries().Any(entry => entry.Key == key && entry.Value == "true"),
                "independent local preference read retains the opt-in");
            Console.WriteLine("Native paragraph streaming accepted: opt-in local display only, raw work log and peer remain exact, default unchanged.");
        }
        finally
        {
            if (settings.IsVisible) settings.Close();
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static bool CodeVisible(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
            .Any(item => item.IsAttachedToVisualTree() && item.IsEffectivelyVisible &&
                item.Classes.Contains("markdownCodeText") && LiteralText(item).Contains("x()", StringComparison.Ordinal));

        static string LiteralText(FindTextBlock text) => text.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : text.Text ?? "";

        Point At(FindTextBlock text, int character)
        {
            var caret = text.TextLayout.HitTestTextPosition(character);
            return text.TranslatePoint(new Point(text.Padding.Left + caret.Left + 0.5,
                text.Padding.Top + caret.Center.Y), window) ?? throw new InvalidOperationException("Detached visible paragraph.");
        }
    }
}
