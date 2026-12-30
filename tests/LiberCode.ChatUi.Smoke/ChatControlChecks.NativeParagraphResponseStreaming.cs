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
    internal static void NativeParagraphResponseStreaming(bool documentWide = false)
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
            if (documentWide)
            {
                Require(toggle is { IsChecked: true } && observer.ReadSetting(key) == "true" && Untouched(),
                    "exact mounted opt-in local presentation owns durable preference and untouched provider/draft state");
                var cases = new[]
                {
                    (Id: "reference", Raw: "[ref]\n\n[ref]: /later", Held: (string?)null, Math: (string?)null),
                    (Id: "html", Raw: "<details>\n\nbody\n\n</details>", Held: (string?)null, Math: (string?)null),
                    (Id: "display-math", Raw: "$$\na\n\nb\n$$", Held: (string?)null, Math: (string?)"a\n\nb"),
                    (Id: "display-math-spaces", Raw: "$$  \na\n\nb\n$$  ", Held: (string?)null, Math: (string?)"a\n\nb"),
                    (Id: "nonformula-double-dollar", Raw: "$$notmath\n\nTail", Held: (string?)"$$notmath\n\n", Math: (string?)null),
                    (Id: "price", Raw: "Price $5\n\nThen $10", Held: (string?)"Price $5\n\n", Math: (string?)null),
                    (Id: "fenced-dollars", Raw: "Prelude\n\n```text\n$$\na\n\nb\n$$\n```\n\nTail",
                        Held: (string?)"Prelude\n\n```text\n$$\na\n\nb\n$$\n```\n\n", Math: (string?)null)
                };
                foreach (var vector in cases)
                {
                    var model = Make("document-wide-" + vector.Id);
                    vm.ActiveTurns.Add(model);
                    var actual = Body(model);
                    var elapsed = Stopwatch.StartNew();
                    Update(model, vector.Raw);
                    var immediate = actual.SourceText;
                    Pump(30);
                    Require(elapsed.ElapsedMilliseconds < 800 && model.StreamingText == vector.Raw &&
                        actual.SourceText == immediate && Untouched() &&
                        actual.IsAttachedToVisualTree() && actual.IsEffectivelyVisible && ReferenceEquals(actual.Turn, model),
                        "exact mounted document-wide snapshot observed before the idle timer, raw and durable state unchanged");
                    var math = actual.GetVisualDescendants().OfType<FindTextBlock>()
                        .Where(block => block.IsAttachedToVisualTree() && block.IsEffectivelyVisible &&
                            block.IsArrangeValid && block.Bounds.Height > 0 && block.Classes.Contains("markdownDisplayMath"))
                        .Select(LiteralText).ToArray();
                    if (vector.Id == "display-math")
                    {
                        Console.WriteLine("Native document-wide math preflight: actual opted-in source, exact raw formula and unchanged independent durable state before idle.");
                        if (immediate == "$$\na\n\n" && math.Length == 0)
                            Console.WriteLine("Native document-wide math OLD red: mounted source split inside literal display formula; no rendered math before idle.");
                    }
                    Require(immediate == (vector.Held ?? vector.Raw) &&
                        math.SequenceEqual(vector.Math is null ? Array.Empty<string>() : new[] { vector.Math }),
                        "exact native document-wide fallback and mounted math must not split, while ordinary dollar prices and literal fences retain boundaries");
                    if (vector.Id == "fenced-dollars")
                        Require(actual.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                            block.IsAttachedToVisualTree() && block.IsEffectivelyVisible &&
                            block.Classes.Contains("markdownCodeText") && LiteralText(block) == "$$\na\n\nb\n$$"),
                            "literal dollar fence remains actual code, never a rendered display formula");
                    if (vector.Held is not null)
                    {
                        RunTimerLoop();
                        Require(Body(model).SourceText == vector.Raw && model.StreamingText == vector.Raw,
                            "ordinary held dollar price or fence settles on the existing dispatcher idle");
                    }
                    Require(model.StreamingText == vector.Raw && Body(model).SourceText == vector.Raw && Untouched(),
                        "complete raw and mounted source remain exactly untrimmed before existing settlement projection");
                    var workLog = (TurnWorkLog)finish.Invoke(model, [DateTimeOffset.UtcNow, (long?)null])!;
                    // FinishWorkLog already trims outer whitespace. Exercise
                    // that existing contract without weakening the raw or
                    // actual mounted source witnesses above and below.
                    var expectedWorkLog = vector.Id == "display-math-spaces" ? "$$  \na\n\nb\n$$" : vector.Raw;
                    Require(expectedWorkLog == vector.Raw.Trim(), "fixture expected settlement equals existing trim contract exactly");
                    Console.WriteLine($"Native document-wide settlement vector: {vector.Id}; raw={model.StreamingText.Length}; mounted={Body(model).SourceText.Length}; workLog={workLog.FinalMarkdown.Length}; expected={expectedWorkLog.Length}.");
                    Require(workLog.FinalMarkdown == expectedWorkLog && model.StreamingText == vector.Raw &&
                        Body(model).SourceText == vector.Raw && Untouched(),
                        "existing normalized work log and exact untrimmed raw/mounted source preserve independent durable state for each vector");
                    model.IsLive = false;
                    vm.ActiveTurns.Remove(model);
                }
                var appended = Make("document-wide-append-opener");
                vm.ActiveTurns.Add(appended);
                var mounted = Body(appended);
                const string pricePrefix = "Intro\n\n";
                const string lone = pricePrefix + "$";
                const string opener = lone + "$";
                const string closed = opener + "\na\n\nb\n$$";
                var beforeOpener = Stopwatch.StartNew();
                Update(appended, lone);
                Require(mounted.SourceText == pricePrefix && appended.StreamingText == lone,
                    "a lone literal dollar still uses the existing held ordinary tail before an actual delimiter exists");
                Update(appended, opener);
                Require(beforeOpener.ElapsedMilliseconds < 800 && mounted.SourceText == opener &&
                    appended.StreamingText == opener && !mounted.GetVisualDescendants().OfType<FindTextBlock>()
                        .Any(block => block.Classes.Contains("markdownDisplayMath")) && Untouched(),
                    "a real appended second dollar immediately retires the held tail without prematurely rendering an unfinished formula");
                Update(appended, closed);
                Require(mounted.SourceText == closed && appended.StreamingText == closed,
                    "the appended closing literal delimiter publishes the entire current snapshot immediately");
                Pump(30);
                Require(beforeOpener.ElapsedMilliseconds < 800 &&
                    mounted.GetVisualDescendants().OfType<FindTextBlock>().Count(block =>
                        block.IsAttachedToVisualTree() && block.IsEffectivelyVisible && block.IsArrangeValid &&
                        block.Bounds.Height > 0 && block.Classes.Contains("markdownDisplayMath") && LiteralText(block) == "a\n\nb") == 1 &&
                    Untouched(), "exact appended math is actually mounted before the previous held snapshot could idle");
                RunTimerLoop();
                Require(Body(appended).SourceText == closed && appended.StreamingText == closed && Untouched(),
                    "superseded held lone-dollar idle cannot replace the newest complete formula or durable state");
                appended.IsLive = false;
                vm.ActiveTurns.Remove(appended);
                Console.WriteLine("Native document-wide math append: actual lone-dollar hold, appended opener and complete formula retire stale idle without source mutation.");
                Console.WriteLine("Native document-wide math accepted: exact three frozen sources remain whole; literal prices, nonformula doubled dollars and fenced dollars retain ordinary boundaries, raw and durable state unchanged.");
                return;
            }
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
