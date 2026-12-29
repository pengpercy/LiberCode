using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen turnDetailAnnouncement.test.ts:82–110,174–182. A disposable
    // Codex JSON-RPC peer drives the real native sender and accessibility
    // channel. This test does not open a network, speak or run a real agent.
    internal static void NativeTimelineProgressAnnouncement(bool revisitActive = false)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the offline native Codex JSON-RPC fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "assistant-progress-fixture";
        const string prompt = "Check the ordinary offline reply.";
        const string oldProgress = "Historical assistant progress must stay silent.";
        const string peerProgress = "The other conversation already has progress.";
        const string peerFinal = "The other conversation already has a final reply.";
        const string first = "First assistant block before a tool.";
        const string second = "Second assistant block before a reply.";
        const string third = "This block only receives an unrelated turn receipt.";
        const string incomplete = "This block has not completed.";
        const string muted = "This completed block was explicitly muted.";
        const string resumed = "This block completed after re-enabling.";
        const string final = "Final answer must not be narrated as progress.";
        var root = Directory.CreateTempSubdirectory("native-assistant-progress-");
        var profile = root.CreateSubdirectory("profile");
        MainWindow? window = null;
        MainWindowViewModel? workspace = null;
        try
        {
            var binary = Path.Combine(root.FullName, "codex-inert-fixture");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, sys, time
                from pathlib import Path
                home = Path(__file__).parent / "profile"
                native_thread = "fixture-announcement-thread"
                native_turn = "fixture-announcement-turn"
                def emit(frame):
                    print(json.dumps(frame, separators=(",", ":")), flush=True)
                def notify(method, receipt_turn=native_turn, **fields):
                    emit({"method": method, "params": {"threadId": native_thread, "turnId": receipt_turn, **fields}})
                def delta(item, text):
                    notify("item/agentMessage/delta", itemId=item, delta=text)
                def complete(item, text, turn=native_turn, phase="commentary"):
                    notify("item/completed", turn, item={"id": item, "type":"agentMessage", "text":text, "phase":phase})
                def tool(item):
                    # A displayed work notification only: there is no command execution in this test binary.
                    notify("item/started", item={"id":item, "type":"commandExecution", "command":item, "status":"inProgress"})
                def mark(step, perform):
                    for _ in range(1800):
                        if (home / f"allow-{step}").exists():
                            break
                        time.sleep(0.01)
                    else:
                        sys.exit(74)
                    perform()
                    (home / f"sent-{step}").touch()
                for line in sys.stdin:
                    event = json.loads(line)
                    method = event.get("method")
                    seq = event.get("id")
                    if method == "initialize":
                        emit({"id": seq, "result":{"userAgent":"fixture/0.155.0"}})
                    elif method in ("skills/list", "model/list"):
                        emit({"id": seq, "result":{"data":[]}})
                    elif method == "account/read":
                        emit({"id": seq, "result":{"account":{"type":"chatgpt"}}})
                    elif method == "thread/start":
                        emit({"id": seq, "result":{"thread":{"id":native_thread}}})
                    elif method == "turn/start":
                        (home / "actual-prompt.json").write_text(json.dumps(event["params"]["input"]))
                        emit({"id": seq, "result":{"turn":{"id":native_turn,"status":"inProgress","startedAt":1700000000}}})
                        mark(1, lambda: delta("one", "First assistant block before a tool."))
                        mark(2, lambda: (complete("one", "First assistant block before a tool."),
                                         complete("one", "First assistant block before a tool.")))
                        mark(3, lambda: (tool("tool-after-completed-one"), tool("tool-after-completed-one")))
                        mark(4, lambda: (delta("two", "Second assistant block before a reply."),
                                         complete("two", "Second assistant block before a reply.")))
                        mark(5, lambda: delta("three", "\n"))
                        mark(6, lambda: delta("three", "This block only receives an unrelated turn receipt."))
                        mark(7, lambda: (complete("three", "This block only receives an unrelated turn receipt.", "other-native-turn"),
                                         tool("tool-after-wrong-turn-receipt")))
                        mark(8, lambda: (delta("uncompleted", "This block has not completed."),
                                         tool("tool-after-no-receipt")))
                        mark(9, lambda: (delta("muted", "This completed block was explicitly muted."),
                                         complete("muted", "This completed block was explicitly muted."),
                                         tool("tool-after-muted-block")))
                        mark(10, lambda: (delta("resumed", "This block completed after re-enabling."),
                                          complete("resumed", "This block completed after re-enabling."),
                                          tool("tool-after-resumed-block")))
                        mark(11, lambda: (delta("final", "Final answer must not be narrated as progress."),
                                          complete("final", "Final answer must not be narrated as progress.", phase="final_answer"),
                                          notify("turn/completed", turn={"id":native_turn, "status":"completed"})))
                    elif seq is not None:
                        emit({"id": seq, "result":{}})
                """);
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:" + project, root.FullName);
            var thread = store.CreateThread(project, "Fixture", "Timeline announcements", selection);
            var other = store.CreateThread(project, "Fixture", "Previously read conversation", selection);
            store.AppendTurn(thread.ThreadId, "Historical prompt", "Historical final answer.", selection,
                workLog: new(Time, 6000, [new(0, oldProgress, Time)], "Historical final answer."));
            store.AppendTurn(other.ThreadId, "Peer prompt", peerFinal, selection,
                workLog: new(Time, 4000, [new(0, peerProgress, Time)], peerFinal));
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(candidate => candidate.ThreadId == thread.ThreadId);
            vm.ActiveTurns.Single().IsWorkExpanded = true;
            var main = window = new MainWindow { DataContext = vm, Width = 1200, Height = 880 };
            var timeline = main.FindControl<MessagesTimeline>("Timeline")!;
            var region = timeline.FindControl<TextBlock>("AssistantProgressAnnouncementRegion");
            var peer = region is null ? null : ControlAutomationPeer.CreatePeerForElement(region);
            var names = new List<(string Name, string AtEvent)>();
            if (peer is not null)
                peer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string { Length: > 0 } text)
                        names.Add((text, peer.GetName()));
                };
            var activityRegion = main.FindControl<TextBlock>("ForegroundThreadActivityRegion");
            var activityPeer = activityRegion is null ? null : ControlAutomationPeer.CreatePeerForElement(activityRegion);
            var activityNames = new List<(string Name, string AtEvent)>();
            if (activityPeer is not null)
                activityPeer.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty && e.NewValue is string { Length: > 0 } text)
                        activityNames.Add((text, activityPeer.GetName()));
                };
            var setting = typeof(SettingsViewModel).GetProperty("AnnounceAssistantProgress");
            main.Show();
            main.Activate();
            Pump(270);
            Require(timeline.IsEffectivelyVisible && ReferenceEquals(timeline.DataContext, vm) &&
                WasRendered("Historical final answer."), "the real MainWindow timeline mounts the existing conversation");
            Require(region is not null && peer is not null,
                "W1025 red: the mounted timeline has no native assistant-progress live region.");
            Require(setting?.GetValue(vm.Settings) is false && names.Count == 0,
                "existing history stays silent and native assistant narration is off by default");
            SetInPreferences(true);
            Require(names.Count == 0 && AutomationProperties.GetLiveSetting(region!) == AutomationLiveSetting.Polite &&
                peer!.GetLiveSetting() == AutomationLiveSetting.Polite && !region!.Focusable && !region.IsFocused,
                "enabling the polite Avalonia peer exposes no old history and does not move focus");

            vm.ComposerText = prompt;
            Pump(100);
            var send = main.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "PrimarySendButton" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            Click(main, send);
            Advance(1, () => vm.IsActiveThreadRunning && WasRendered(first));
            using (var wire = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile.FullName, "actual-prompt.json"))))
            {
                // A stored visible turn without a native checkpoint is sent as
                // an explicit handoff, not as a native resume or a blank thread.
                var expected = "Earlier conversation in this thread. Use this transcript as context for the latest request.\n\n" +
                    "User:\nHistorical prompt\nAssistant (Codex):\n" + oldProgress +
                    "\n\nHistorical final answer.\n\nLatest request:\n" + prompt;
                var items = wire.RootElement.EnumerateArray().ToArray();
                Require(items is [var item] && item.TryGetProperty("type", out var kind) && kind.GetString() == "text" &&
                    item.TryGetProperty("text", out var text) && text.GetString() == expected,
                    $"the real Composer prompt and its exact synthetic history handoff crossed JSON-RPC; wire={wire.RootElement.GetRawText()}");
            }
            Require(names.Count == 0, "a partial assistant block remains silent");
            Require(activityNames is [(var working, var exposedWorking)] &&
                working is ("Working" or "运行中") && working == exposedWorking,
                "native foreground turn announcement old red: real local owned start must announce Working exactly once");
            Require(activityRegion is not null && activityPeer is not null && !activityRegion.Focusable &&
                AutomationProperties.GetLiveSetting(activityRegion) == AutomationLiveSetting.Polite,
                "the start status comes from a dedicated polite nonfocusable native live region");
            Advance(2);
            Require(names.Count == 0, "an owned native completed item does not speak absent a later boundary");
            if (revisitActive)
            {
                // Frozen :174, specifically an already active visit with the
                // persisted preference on. Let the old middle block finish
                // while the peer conversation owns the real timeline; don't
                // simulate an announcement callback or inspect private flags.
                var background = vm.ActiveTurns.Last();
                Require(background.IsLive && WasRendered(first) &&
                    !background.PresentedWorkRows.OfType<TurnProgressViewModel>().Any(row => row.Message.Markdown == first),
                    "capture the actual native live owner before its completed message becomes a middle block");
                vm.SelectThreadCommand.Execute(observer.GetThread(other.ThreadId));
                WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && WasRendered(peerFinal),
                    "real peer selection mounts its completed conversation with announcements enabled");
                vm.ActiveTurns.Single().IsWorkExpanded = true;
                WaitFor(() => WasRendered(peerProgress), "peer historical work is genuinely visible");
                Require(names.Count == 0 && activityNames.Count == 1 && string.IsNullOrEmpty(activityPeer!.GetName()),
                    "enabled preference does not announce the peer history or replay foreground status");
                Advance(3, () => background.IsLive &&
                    background.VisibleActivities.Any(row => row.Item.Title == "tool-after-completed-one") &&
                    background.PresentedWorkRows.OfType<TurnProgressViewModel>().Any(row => row.Message.Markdown == first));
                Require(names.Count == 0 && vm.ActiveThread?.ThreadId == other.ThreadId &&
                    !vm.ActiveTurns.Contains(background),
                    "the exact completed background middle block and tool have settled while peer viewport still owns presentation");
                Console.WriteLine("Native active progress revisit background receipt: original live model received middle block and tool while absent from the peer timeline.");

                vm.SelectThreadCommand.Execute(observer.GetThread(thread.ThreadId));
                WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.IsActiveThreadRunning &&
                    ReferenceEquals(vm.ActiveTurns.LastOrDefault(), background) &&
                    WorkSeen("tool-after-completed-one") && WasRendered(first),
                    "return to active thread mounts the already completed middle block and tool");
                Pump(145);
                Require(setting?.GetValue(vm.Settings) is true &&
                    observer.ReadSetting("accessibility.announce-assistant-progress") == "true" &&
                    names.Count == 0 && activityNames.Count == 1 && string.IsNullOrEmpty(activityPeer!.GetName()),
                    "opening an already active thread while opted in stays silent about its mounted old message and working state");
                Console.WriteLine("Native active progress revisit preflight: opted-in peer and returned active visit mounted historical middle message and existing tool without replay.");

                Advance(4, () => WasRendered(second));
                Require(names.Count == 0, "fresh visible second block is still last and remains silent until a boundary");
                Advance(5);
                Require(names.Count == 0, "leading whitespace is not an announcement boundary");
                Advance(6, () => WasRendered(third));
                Require(names.Count == 1 && ExactSpeech(0, second),
                    "a fresh completed block after the active visit speaks exactly once; mounted first is never replayed");
                Advance(7, () => WorkSeen("tool-after-wrong-turn-receipt"));
                Advance(8, () => WorkSeen("tool-after-no-receipt"));
                Require(names.Count == 1 && !region!.IsFocused,
                    "wrong-turn or incomplete receipts do not replay the history or move focus");
                Console.WriteLine("Native active progress revisit vector: fresh block announces once after boundary, historical middle block not replayed, false receipts silent.");

                SetInPreferences(false);
                Advance(9, () => WorkSeen("tool-after-muted-block"));
                Advance(10, () => WorkSeen("tool-after-resumed-block"));
                Advance(11, () => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                    observer.GetThread(thread.ThreadId)?.Turns.Count == 2);
                Require(names.Count == 1 && WasRendered(final) &&
                    observer.GetThread(thread.ThreadId)!.Turns.Last().Execution?.Status == ThreadStatus.Completed,
                    "real fixture settles successfully while muted and no final or old text is replayed");
                Console.WriteLine("Native active progress revisit accepted: opted-in history silence, one new owned announcement, real durable settlement.");
                return;
            }
            Advance(3, () => WorkSeen("tool-after-completed-one") && WasRendered(first));
            Require(names.Count == 1 && ExactSpeech(0, first), "the next real same-run tool seals and announces the owned completed block");

            Advance(4, () => WasRendered(second));
            Require(names.Count == 1, "the second native completion is still the last message and is silent");
            Advance(5);
            Require(names.Count == 1, "leading whitespace from the next item is not a visible assistant block");
            Advance(6, () => WasRendered(third));
            Require(names.Count == 2 && ExactSpeech(1, second),
                "the next actual nonblank assistant block announces only its predecessor");
            Advance(7, () => WorkSeen("tool-after-wrong-turn-receipt"));
            Require(WasRendered(third) && names.Count == 2, "a completion for a different native turn grants no speech permission");
            Advance(8, () => WorkSeen("tool-after-no-receipt"));
            Require(WasRendered(incomplete) && names.Count == 2, "an uncompleted item cannot be narrated before a tool");

            SetInPreferences(false);
            Require(activityNames.Count == 1 && string.IsNullOrEmpty(activityPeer!.GetName()),
                "opting out clears the old foreground name without replaying Working");
            Advance(9, () => WorkSeen("tool-after-muted-block"));
            Require(WasRendered(muted) && names.Count == 2, "an owned completed and visible block remains silent during opt-out");
            SetInPreferences(true);
            Require(names.Count == 2, "enabling again does not backfill the completed muted block");
            Require(activityNames.Count == 1 && string.IsNullOrEmpty(activityPeer!.GetName()),
                "re-enabling the preference does not re-announce an action already underway");
            Advance(10, () => WorkSeen("tool-after-resumed-block"));
            Require(names.Count == 3 && ExactSpeech(2, resumed), "the next fresh owned result announces after explicit opt-in");
            Advance(11, () => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                observer.GetThread(thread.ThreadId)?.Turns.Count == 2);
            Require(names.Count == 3 && WasRendered(final) && observer.GetThread(thread.ThreadId)!.Turns.Last().Execution?.Status == ThreadStatus.Completed,
                "terminal completion does not announce the final answer as mid-turn progress");

            Require(activityNames.Count == 2 && activityNames[1] is (var done, var exposedDone) &&
                done is ("Completed" or "已完成") && done == exposedDone,
                "only the matching successful durable completion adds one foreground status");
            vm.SelectThreadCommand.Execute(observer.GetThread(other.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && WasRendered(peerFinal),
                "the actual selection mounts another previously completed conversation");
            vm.ActiveTurns.Single().IsWorkExpanded = true;
            WaitFor(() => WasRendered(peerProgress), "the other conversation's existing assistant progress is visible");
            Require(names.Count == 3, "reading another conversation does not announce its existing history");
            Require(activityNames.Count == 2 && string.IsNullOrEmpty(activityPeer!.GetName()),
                "opening another conversation clears the previous foreground announcement without replay");
            vm.SelectThreadCommand.Execute(observer.GetThread(thread.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && WasRendered(final),
                "returning mounts the finished original conversation");
            Require(names.Count == 3 && !region!.IsFocused, "returning does not replay historic assistant progress or take focus");
            Require(activityNames.Count == 2 && string.IsNullOrEmpty(activityPeer!.GetName()) && !activityRegion!.IsFocused,
                "opening another finished conversation and revisiting do not replay Working or Completed");
            Console.WriteLine("Native Codex JSON-RPC progress: two owned boundaries, rearmed opt-in, no wrong-turn/final/history.");

            void SetInPreferences(bool enabled)
            {
                vm.Settings.OpenPage("Appearance");
                vm.IsSettingsOpen = true;
                SettingsWindow? preferences = null;
                WaitFor(() => (preferences = main.OwnedWindows.OfType<SettingsWindow>()
                    .SingleOrDefault(candidate => candidate.IsVisible)) is not null,
                    "the product mounts its real owned preferences window");
                try
                {
                    CheckBox? option = null;
                    WaitFor(() => (option = preferences!.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(
                        candidate => candidate.IsEffectivelyVisible && candidate.Name == "AnnounceAssistantProgressOption")) is not null,
                        "Appearance exposes the announcement opt-in checkbox");
                    Require(option!.IsChecked == !enabled && setting?.GetValue(vm.Settings) is bool value && value == !enabled,
                        "the native checkbox starts at the current preference");
                    option.BringIntoView();
                    Pump(110);
                    Click(preferences!, option);
                    Require(option.IsChecked == enabled && setting?.GetValue(vm.Settings) is bool saved && saved == enabled &&
                        observer.ReadSetting("accessibility.announce-assistant-progress") == (enabled ? "true" : "false"),
                        "a real checkbox click updates both bound preferences and SQLite");
                }
                finally
                {
                    preferences!.Close();
                    main.Activate();
                    Pump(160);
                }
            }

            void Advance(int step, Func<bool>? projected = null)
            {
                File.WriteAllText(Path.Combine(profile.FullName, $"allow-{step}"), "");
                WaitFor(() => File.Exists(Path.Combine(profile.FullName, $"sent-{step}")) && (projected?.Invoke() ?? true),
                    $"ordinary native fixture has received and projected phase {step}");
                Pump(145);
            }

            bool WorkSeen(string value) => vm.ActiveTurns.LastOrDefault()?.VisibleActivities.Any(row => row.Item.Title == value) == true;
            bool WasRendered(string text) => timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(
                body => body.IsEffectivelyVisible && body.SourceText.Trim() == text);
            bool ExactSpeech(int index, string expected) => names.Count > index &&
                names[index].AtEvent == names[index].Name &&
                (names[index].Name == "Assistant: " + expected || names[index].Name == "助手：" + expected);
        }
        finally
        {
            for (var i = 1; i <= 11; i++) File.WriteAllText(Path.Combine(profile.FullName, $"allow-{i}"), "");
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
    }
}
