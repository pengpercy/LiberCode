using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen OrchestratorReplayRecovery.integration.test.ts:275 (Codex), two
    // actually reconstructed native application runtimes and one exact local
    // inert app-server identity. No real provider or remote action.
    internal static void NativeCodexRestartResumeFrozen275()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the isolated Linux native fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "codex-restart-resume-frozen-275";
        const string first = "Respond with exactly: provider thread resume fixture first turn complete";
        const string second = "Using the conversation history available in this resumed thread, first repeat the exact final answer you gave in the previous turn. Then on a new line write exactly: provider thread resume fixture second turn complete";
        const string firstFinal = "provider thread resume fixture first turn complete";
        const string secondFinal = "provider thread resume fixture second turn complete";
        const string native = "frozen-resumed-native-275";
        const string peerDraft = "Independent unsent peer draft";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var profile = fixture.Root.CreateSubdirectory("profile").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        var wire = Path.Combine(profile, "wire.ndjson");
        var binary = Path.Combine(fixture.Root.FullName, "codex-inert-frozen-275");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
            "the actual fixture starts with application updates and Git transport disabled");
        try
        {
            // As in NativeQueuedEditStartsAway, the only configured endpoint
            // is this absolute, local JSON-RPC fixture. It never executes a
            // command, invokes a provider, reads credentials or opens a socket.
            Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty-bin").FullName);
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, os, sys
                from pathlib import Path
                home = Path(__file__).parent / "profile"
                native = "frozen-resumed-native-275"
                first = "Respond with exactly: provider thread resume fixture first turn complete"
                second = "Using the conversation history available in this resumed thread, first repeat the exact final answer you gave in the previous turn. Then on a new line write exactly: provider thread resume fixture second turn complete"
                first_final = "provider thread resume fixture first turn complete"
                second_final = "provider thread resume fixture second turn complete"
                created = home / "native-created"
                completed = home / "first-completed"
                second_completed = home / "second-completed"
                admitted = None
                def emit(frame):
                    print(json.dumps(frame, separators=(",", ":")), flush=True)
                def record(kind, **fields):
                    with (home / "wire.ndjson").open("a") as stream:
                        stream.write(json.dumps({"kind":kind, "pid":os.getpid(), **fields}) + "\n")
                def reject(seq, kind):
                    record("refused", method=kind)
                    emit({"id":seq,"error":{"code":-32602,"message":"unexpected inert fixture input"}})
                for line in sys.stdin:
                    message = json.loads(line)
                    kind, seq = message.get("method"), message.get("id")
                    params = message.get("params", {})
                    if kind == "initialize":
                        emit({"id":seq,"result":{"userAgent":"fixture/0.155.0"}})
                    elif kind in ("skills/list", "model/list"):
                        emit({"id":seq,"result":{"data":[]}})
                    elif kind == "account/read":
                        emit({"id":seq,"result":{"account":{"type":"chatgpt"}}})
                    elif kind == "thread/start":
                        if created.exists() or admitted is not None:
                            reject(seq, kind)
                            continue
                        created.write_text(native)
                        admitted = "first"
                        record(kind, native=native)
                        emit({"id":seq,"result":{"thread":{"id":native}}})
                    elif kind == "thread/resume":
                        if admitted is not None or not created.exists() or created.read_text() != native or not completed.exists() or second_completed.exists() or params.get("threadId") != native:
                            reject(seq, kind)
                            continue
                        admitted = "second"
                        record(kind, native=params["threadId"])
                        emit({"id":seq,"result":{"thread":{"id":native}}})
                    elif kind == "thread/unload":
                        emit({"id":seq,"result":{"status":"unloaded"}})
                    elif kind == "thread/unsubscribe":
                        emit({"id":seq,"result":{}})
                    elif kind == "turn/start":
                        parts = params.get("input", [])
                        expected = first if admitted == "first" else second
                        if admitted not in ("first", "second") or params.get("threadId") != native or len(parts) != 1 or parts[0].get("type") != "text" or parts[0].get("text") != expected or (admitted == "first" and completed.exists()) or (admitted == "second" and second_completed.exists()):
                            reject(seq, kind)
                            continue
                        turn = "frozen-first-turn" if admitted == "first" else "frozen-second-turn"
                        text = first_final if admitted == "first" else first_final + "\n" + second_final
                        record(kind, native=params["threadId"], prompt=parts[0]["text"], turn=turn)
                        emit({"id":seq,"result":{"turn":{"id":turn,"status":"inProgress","startedAt":1700000000}}})
                        emit({"method":"turn/started","params":{"threadId":native,"turn":{"id":turn,"status":"inProgress"}}})
                        emit({"method":"item/agentMessage/delta","params":{"threadId":native,"turnId":turn,"itemId":"final-"+turn,"delta":text}})
                        emit({"method":"item/completed","params":{"threadId":native,"turnId":turn,"item":{"id":"final-"+turn,"type":"agentMessage","text":text,"phase":"final_answer"}}})
                        (completed if admitted == "first" else second_completed).touch()
                        emit({"method":"turn/completed","params":{"threadId":native,"turn":{"id":turn,"status":"completed"}}})
                    elif seq is not None:
                        emit({"id":seq,"result":{}})
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var selection = new ModelSelection("frozen-codex-resume-275", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline frozen Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile));
            string target, peer;
            using (var seed = new SqliteOrchestrationEngine(db))
            {
                seed.WriteSetting("providers.enableUpdateChecks", "false");
                seed.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                    LiberCodeJsonContext.Default.ListProviderInstanceInfo));
                seed.WriteSetting("project.location:" + project, checkout);
                target = seed.CreateThread(project, "Fixture", "Frozen Codex resume", selection).ThreadId;
                peer = seed.CreateThread(project, "Fixture", "Independent local conversation", selection).ThreadId;
                seed.WriteComposerDraft(peer, peerDraft);
            }

            // Each phase constructs and disposes its own real VM/provider router
            // and independently opened durable SQLite engine. The second
            // does not inherit an in-memory driver/session or old VM.
            ChatTurnRecord RunPhase(string prompt, string final, int count, string? priorJson)
            {
                using var store = new SqliteOrchestrationEngine(db);
                using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                vm.ActiveThread = null;
                vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == peer);
                var window = new MainWindow { Width = 1250, Height = 850, DataContext = vm };
                try
                {
                    window.Show(); window.Activate();
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    var send = composer.FindControl<Button>("PrimarySendButton")!;
                    Await(() => window.IsActive && sidebar.IsEffectivelyVisible && input.IsEffectivelyVisible &&
                        vm.ActiveThread?.ThreadId == peer && input.Text == peerDraft &&
                        vm.Providers is [var only] && only.InstanceId == selection.InstanceId &&
                        only.Configuration?.BinaryPath == binary,
                        "fresh native window and exact configured inert endpoint, independent peer draft");
                    var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                        button.DataContext is ThreadRow data && data.Thread.ThreadId == target);
                    Click(window, row);
                    Await(() => vm.ActiveThread?.ThreadId == target && input.IsEffectivelyVisible &&
                        (input.Text ?? "") == "" && vm.ActiveTurns.Count == count - 1 &&
                        reader.ReadProviderStartup(target) is null && reader.ReadComposerQueue().Count == 0,
                        "physical local sidebar selection restores only this exact durable conversation");
                    if (priorJson is not null)
                    {
                        var kept = reader.GetThread(target)!.Turns.Single();
                        Require(ExactJson(kept) == priorJson &&
                            kept.Execution is { Status: ThreadStatus.Completed, NativeSessionConfirmed: true, SessionId: native } &&
                            vm.ActiveTurns.Single().Record.TurnId == kept.TurnId &&
                            timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                                body.Name == "SettledAssistantMessage" && body.IsEffectivelyVisible &&
                                body.Turn?.Record.TurnId == kept.TurnId && body.SourceText == firstFinal),
                            "fresh actual runtime renders the original completed native turn unchanged before sending anything");
                    }

                    if (!input.IsFocused) input.Focus();
                    Require(input.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), input), "actual native composer owns text input");
                    input.SelectAll();
                    window.KeyTextInput(prompt);
                    Await(() => input.Text == prompt && vm.ComposerText == prompt &&
                        send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "actual authored frozen prompt is ready");
                    var point = Center(send, window);
                    Require(window.InputHitTest(point) is Avalonia.Visual hit &&
                        (ReferenceEquals(hit, send) || send.IsVisualAncestorOf(hit)),
                        "actual current mounted send button owns the physical pointer hit");
                    Click(window, send);
                    Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                        reader.GetThread(target)?.Turns.Count == count &&
                        reader.ReadProviderStartup(target) is null &&
                        vm.ActiveTurns.Count == count && (input.Text ?? "") == "",
                        "actual physical Composer submission settles the exact owned durable native run");
                    var saved = reader.GetThread(target)!.Turns;
                    var completed = saved[^1];
                    Require(completed.UserMessage == prompt && completed.AssistantMarkdown == final &&
                        completed.Execution is { Selection: var completedSelection, Status: ThreadStatus.Completed, Started: true, NativeSessionConfirmed: true,
                            SessionId: native, SessionScope.Length: > 0, ApplicationRunId.Length: > 0,
                            ContextTransferAttached: false, FreshContext: false } && completedSelection == selection &&
                        !completed.IsInherited && reader.ReadComposerQueue().Count == 0 &&
                        reader.ReadComposerDraft(peer) == peerDraft &&
                        reader.GetThread(peer)?.Turns.Count == 0 &&
                        (priorJson is null || ExactJson(saved[0]) == priorJson),
                        "exact persisted native completion, peer/draft/queue untouched and original turn immutable");
                    Await(() => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                        body.Name == "SettledAssistantMessage" && body.IsEffectivelyVisible &&
                        body.Turn?.Record.TurnId == completed.TurnId && body.SourceText == final),
                        "same exact final response is actually mounted in the native transcript");
                    return completed;
                }
                finally
                {
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }

            static void Await(Func<bool> ready, string description)
            {
                var elapsed = Stopwatch.StartNew();
                while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(12)) Pump(20);
                Require(ready(), description);
            }

            JsonElement[] Frames() => !File.Exists(wire) ? [] : File.ReadAllLines(wire).Select(line =>
            {
                using var json = JsonDocument.Parse(line);
                return json.RootElement.Clone();
            }).ToArray();
            static string Kind(JsonElement frame) => frame.GetProperty("kind").GetString()!;
            static int Pid(JsonElement frame) => frame.GetProperty("pid").GetInt32();
            static string ExactJson(ChatTurnRecord value) => JsonSerializer.Serialize(value, LiberCodeJsonContext.Default.ChatTurnRecord);
            static bool Exited(int pid)
            {
                try { using var process = Process.GetProcessById(pid); return process.HasExited; }
                catch (ArgumentException) { return true; }
            }

            var firstTurn = RunPhase(first, firstFinal, 1, priorJson: null);
            var originalJson = ExactJson(firstTurn);
            var phaseOne = Frames();
            Require(phaseOne.Select(Kind).SequenceEqual(["thread/start", "turn/start"]) &&
                phaseOne.All(frame => frame.GetProperty("native").GetString() == native) &&
                phaseOne[1].GetProperty("prompt").GetString() == first &&
                phaseOne[1].GetProperty("turn").GetString() == "frozen-first-turn" &&
                Pid(phaseOne[0]) == Pid(phaseOne[1]),
                "one exact local app-server session and first native prompt only");
            var firstPid = Pid(phaseOne[0]);
            Await(() => Exited(firstPid), "first disposed native app-server process has actually exited");
            Console.WriteLine("Native Codex restart resume first runtime: one actual physical send, confirmed native identity, durable reply and first process exited.");

            var secondTurn = RunPhase(second, firstFinal + "\n" + secondFinal, 2, originalJson);
            var frames = Frames();
            var firstExecution = firstTurn.Execution!;
            var secondExecution = secondTurn.Execution!;
            Require(frames.Select(Kind).SequenceEqual(["thread/start", "turn/start", "thread/resume", "turn/start"]) &&
                frames.All(frame => frame.GetProperty("native").GetString() == native) &&
                frames.Take(2).All(frame => Pid(frame) == firstPid) &&
                Pid(frames[2]) == Pid(frames[3]) && Pid(frames[2]) != firstPid &&
                frames[1].GetProperty("prompt").GetString() == first &&
                frames[3].GetProperty("prompt").GetString() == second &&
                frames[3].GetProperty("turn").GetString() == "frozen-second-turn" &&
                firstTurn.TurnId != secondTurn.TurnId &&
                firstExecution.ApplicationRunId != secondExecution.ApplicationRunId &&
                firstExecution.SessionScope == secondExecution.SessionScope &&
                firstExecution.SessionId == secondExecution.SessionId,
                "new actual app-server process resumed the same native identity, exactly two isolated prompts and no replay/new thread");
            Await(() => Exited(Pid(frames[2])), "second disposed app-server process exits too");
            using var finalReader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Require(finalReader.GetThread(target)?.Turns is [var original, var resumed] &&
                ExactJson(original) == originalJson && ExactJson(resumed) == ExactJson(secondTurn) &&
                finalReader.ReadProviderStartup(target) is null && finalReader.ReadComposerQueue().Count == 0 &&
                finalReader.ReadComposerDraft(peer) == peerDraft && finalReader.GetThread(peer)?.Turns.Count == 0,
                "independent durable reopen confirms both exact completions, original immutable, receipts cleared and peer unchanged");
            Console.WriteLine("Native Codex restart resume accepted: two actual reconstructed runtimes, exact single native session, distinct process and run IDs, two wire prompts without replay, durable original intact.");
        }
        finally { Environment.SetEnvironmentVariable("PATH", previousPath); }
    }
}
