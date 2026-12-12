using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeQueuedEditStartsAway() => CheckNativeQueuedEditStartsAway(returnBeforeAck: false);
    internal static void NativeQueuedEditReturnsBeforeAck() => CheckNativeQueuedEditStartsAway(returnBeforeAck: true);

    private static void CheckNativeQueuedEditStartsAway(bool returnBeforeAck)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires this opt-in Linux native fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string first = "Hold the first local fixture turn";
        const string original = "The exact original queued body";
        const string authored = "A's edited text should become its ordinary draft";
        const string bDraft = "Independent draft B";
        const string project = "queued-edit-starts-away-fixture";
        var root = Directory.CreateTempSubdirectory("libercode-queue-starts-away-");
        var path = Path.Combine(root.FullName, "fixture.sqlite");
        var profile = root.CreateSubdirectory("profile");
        var wire = Path.Combine(profile.FullName, "prompt-wire.ndjson");
        var releaseFirst = Path.Combine(profile.FullName, "release-first");
        var releaseSecond = Path.Combine(profile.FullName, "release-second");
        var releaseAck = Path.Combine(profile.FullName, "release-second-ack");
        try
        {
            var binary = Path.Combine(root.FullName, "codex-inert-fixture");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, sys, time
                from pathlib import Path
                home = Path(__file__).parent / "profile"
                first = "Hold the first local fixture turn"
                original = "The exact original queued body"
                thread = "native-queue-away-fixture"
                def emit(message):
                    print(json.dumps(message, separators=(",", ":")), flush=True)
                for line in sys.stdin:
                    event = json.loads(line)
                    kind, seq = event.get("method"), event.get("id")
                    if kind == "initialize":
                        emit({"id":seq,"result":{"userAgent":"fixture/0.155.0"}})
                    elif kind == "skills/list" or kind == "model/list":
                        emit({"id":seq,"result":{"data":[]}})
                    elif kind == "account/read":
                        emit({"id":seq,"result":{"account":{"type":"chatgpt"}}})
                    elif kind in ("thread/start", "thread/resume"):
                        emit({"id":seq,"result":{"thread":{"id":thread}}})
                    elif kind == "thread/unload":
                        emit({"id":seq,"result":{"status":"unloaded"}})
                    elif kind == "turn/start":
                        parts = event.get("params", {}).get("input", [])
                        texts = [part.get("text") for part in parts if part.get("type") == "text"]
                        with (home / "prompt-wire.ndjson").open("a") as ledger:
                            ledger.write(json.dumps(texts) + "\n")
                        if texts == [first]:
                            turn, release = "turn-first", "release-first"
                        elif texts == [original]:
                            turn, release = "turn-queued", "release-second"
                            (home / "second-request-seen").touch()
                            for _ in range(1000):
                                if (home / "release-second-ack").exists():
                                    break
                                time.sleep(0.02)
                            else:
                                sys.exit(75)
                        else:
                            emit({"id":seq,"error":{"code":-32602,"message":"unexpected inert fixture input"}})
                            continue
                        emit({"id":seq,"result":{"turn":{"id":turn,"status":"inProgress","startedAt":1700000000}}})
                        emit({"method":"turn/started","params":{"threadId":thread,"turn":{"id":turn,"status":"inProgress"}}})
                        if release == "release-second":
                            (home / "second-ack-emitted").touch()
                        for _ in range(1000):
                            if (home / release).exists():
                                break
                            time.sleep(0.02)
                        else:
                            sys.exit(74)
                        emit({"method":"turn/completed","params":{"threadId":thread,"turn":{"id":turn,"status":"completed"}}})
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture-codex-queue-away", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            var a = store.CreateThread(project, "Fixture", "Queued edit owner", selection);
            var b = store.CreateThread(project, "Fixture", "Independent conversation", selection);
            store.WriteComposerDraft(b.ThreadId, bDraft);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == b.ThreadId);
            var window = new MainWindow { Width = 1250, Height = 850, DataContext = vm };
            try
            {
                window.Show();
                Pump(180);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var editor = composer.FindControl<TextBox>("QueuedEditInput")!;
                Open(a.ThreadId);
                Type(input, first, () => vm.ComposerText == first);
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Await(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the native Composer can start the owned offline run");
                Click(window, send);
                var follow = composer.FindControl<Button>("FollowUpSendButton")!;
                Await(() => vm.IsActiveThreadRunning && vm.CanSendActiveFollowUp &&
                    Prompts().SequenceEqual([first]) && follow.IsEffectivelyVisible,
                    "the first real provider turn is running and held before completion");
                Type(input, original, () => vm.ComposerText == original);
                Await(() => follow.IsEffectivelyEnabled, "the real follow-up queue action is enabled");
                var menu = follow.ContextMenu!;
                var center = follow.TranslatePoint(new Point(follow.Bounds.Width / 2, follow.Bounds.Height / 2), window)!.Value;
                window.MouseDown(center, MouseButton.Right);
                window.MouseUp(center, MouseButton.Right);
                Await(() => menu.IsOpen, "right-click opens the actual follow-up action menu");
                var queue = menu.Items.OfType<MenuItem>().ElementAt(1);
                Require(queue.IsEffectivelyEnabled, "explicit Queue is available on the real follow-up menu");
                queue.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Await(() => vm.QueuedPrompts.Count == 1 && vm.ComposerText.Length == 0 &&
                    observer.ReadComposerQueue().Any(x => x.ThreadId == a.ThreadId && !x.Claimed && x.Text == original),
                    "explicit Queue consumes the ordinary draft and leaves the exact original receipt unclaimed");
                var id = vm.QueuedPrompts.Single().Id;
                ToggleButton? FindHeader() => composer.GetVisualDescendants().OfType<ToggleButton>()
                    .SingleOrDefault(x => x.IsEffectivelyVisible && x.Classes.Contains("quietToggle"));
                Await(() => FindHeader() is not null, "the actual queue drawer has displayed its disclosure control");
                var header = FindHeader()!;
                if (header.IsChecked != true)
                {
                    Require(header.Focus(), "the real queue disclosure accepts keyboard focus");
                    window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                    window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                }
                Await(() => header.IsChecked == true && vm.IsQueueExpanded,
                    "the real queue disclosure is open and bound to the active queue");
                Await(() => FindEdit() is { IsEffectivelyEnabled: true }, "the exact native queued row exposes Edit");
                FindEdit()!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Await(() => editor.IsEffectivelyVisible && editor.IsFocused && editor.Text == original, "the real queued edit shows the original body");
                Type(editor, authored, () => vm.QueuedEditText == authored);
                Open(b.ThreadId);
                Require(input.Text == bDraft && !editor.IsEffectivelyVisible && string.IsNullOrEmpty(observer.ReadComposerDraft(a.ThreadId)) &&
                    observer.ReadComposerDraft(b.ThreadId) == bDraft && Prompts().SequenceEqual([first]) &&
                    observer.ReadComposerQueue().Single(x => x.Id == id) is { Claimed: false, Text: original },
                    "leaving the held run never saves or sends the parked edit in either conversation");
                File.WriteAllText(releaseFirst, "");
                Await(() => File.Exists(Path.Combine(profile.FullName, "second-request-seen")) &&
                    Prompts().SequenceEqual([first, original]) &&
                    observer.ReadComposerQueue().Single(x => x.Id == id) is { Claimed: true, Text: original },
                    "the exact original queued run is claimed and written once before its deliberately held native ACK");
                Require(string.IsNullOrEmpty(observer.ReadComposerDraft(a.ThreadId)) &&
                    !File.Exists(Path.Combine(profile.FullName, "second-ack-emitted")),
                    "queue claim and outbound bytes alone do not recover the parked edit");
                if (returnBeforeAck)
                {
                    Open(a.ThreadId);
                    Require(string.IsNullOrEmpty(input.Text) && !editor.IsEffectivelyVisible &&
                        observer.ReadComposerDraft(b.ThreadId) == bDraft,
                        "returning before acceptance still shows an empty ordinary composer, not a stale queue edit");
                }
                File.WriteAllText(releaseAck, "");
                Await(() => File.Exists(Path.Combine(profile.FullName, "second-ack-emitted")) &&
                    Prompts().SequenceEqual([first, original]) && observer.GetThread(a.ThreadId)!.Turns.Count == 1,
                    "the exact unchanged queue receipt goes over Codex wire once and receives turn/start while A is away");
                Require((returnBeforeAck || vm.ActiveThread?.ThreadId == b.ThreadId && input.Text == bDraft) && !editor.IsEffectivelyVisible &&
                    observer.ReadComposerDraft(b.ThreadId) == bDraft && observer.GetThread(b.ThreadId)!.Turns.Count == 0,
                    "A's newly running queue does not alter or reroute the active B composer");
                Await(() => observer.ReadComposerDraft(a.ThreadId) == authored,
                    "the accepted original queued run must recover the exact parked text into A's durable ordinary draft before returning");
                if (!returnBeforeAck) Open(a.ThreadId);
                Await(() => input.Text == authored && !editor.IsEffectivelyVisible,
                    "the actual A Composer restores the recovered text as an ordinary draft, not a running queue edit");
                Require(!File.Exists(releaseSecond) && Prompts().SequenceEqual([first, original]),
                    "the second run still waits and the authored edit was never sent");
                File.WriteAllText(releaseSecond, "");
                Await(() => observer.GetThread(a.ThreadId)!.Turns.Count == 2 && !vm.IsActiveThreadRunning,
                    "the explicitly released inert queued turn settles exactly once");
                Require(observer.GetThread(a.ThreadId)!.Turns.Select(turn => turn.UserMessage).SequenceEqual([first, original]) &&
                    observer.ReadComposerDraft(a.ThreadId) == authored && observer.ReadComposerDraft(b.ThreadId) == bDraft &&
                    Prompts().SequenceEqual([first, original]), "settling neither consumes the recovered draft nor replays it");

                Button? FindEdit() => composer.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.DataContext is QueuedPrompt row && row.Id == id &&
                    x.Classes.Contains("tool") && Grid.GetColumn(x) == 1);
                void Open(string owner)
                {
                    Click(window, sidebar.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible &&
                        x.Classes.Contains("threadRow") && x.DataContext is ThreadRow row && row.Thread.ThreadId == owner));
                    Await(() => vm.ActiveThread?.ThreadId == owner, "real sidebar activates the requested conversation");
                    Pump(80);
                }
                void Type(TextBox box, string body, Func<bool> vmUpdated)
                {
                    box.Focus();
                    box.SelectAll();
                    window.KeyTextInput(body);
                    Await(() => box.Text == body && vmUpdated(), "native text input authors the exact intended text");
                }
            }
            finally
            {
                File.WriteAllText(releaseFirst, "");
                File.WriteAllText(releaseAck, "");
                File.WriteAllText(releaseSecond, "");
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        string[] Prompts() => !File.Exists(wire) ? [] : File.ReadLines(wire).Where(line => line.EndsWith(']'))
            .Select(line => JsonSerializer.Deserialize<string[]>(line) is { Length: 1 } text ? text[0] : throw new InvalidOperationException("unexpected input parts"))
            .ToArray();
        static void Await(Func<bool> ready, string reason)
        {
            for (var elapsed = 0; elapsed < 9000 && !ready(); elapsed += 20) Pump(20);
            Require(ready(), reason);
        }
    }
}
