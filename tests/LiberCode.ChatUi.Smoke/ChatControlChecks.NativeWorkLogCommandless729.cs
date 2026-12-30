using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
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
    // Frozen threadFeed.test.ts:729: passive native equivalent of a running
    // command with absent command text, and its collapsed group stand-in.
    // The existing offline JSON-RPC fixture route emits display receipts only;
    // neither the literal "shell" nor the empty command is ever executed.
    internal static void NativeWorkLogCommandless729()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the existing offline native Codex fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "commandless-worklog-frozen729";
        const string prompt = "Inspect the inert command receipt.";
        const string answer = "Only the synthetic display receipts were returned.";
        var root = Directory.CreateTempSubdirectory("native-commandless729-");
        var profile = root.CreateSubdirectory("profile");
        var database = Path.Combine(root.FullName, "fixture.db");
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
                native_thread = "fixture-commandless-thread"
                native_turn = "fixture-commandless-turn"
                def emit(frame):
                    print(json.dumps(frame, separators=(",", ":")), flush=True)
                def notify(method, **fields):
                    frame = {"method": method, "params": {"threadId": native_thread, "turnId": native_turn, **fields}}
                    with (home / "emitted-receipts.jsonl").open("a") as receipts:
                        receipts.write(json.dumps(frame, separators=(",", ":")) + "\n")
                    emit(frame)
                def command(method, item, text, state):
                    notify(method, item={"id":item, "type":"commandExecution", "command":text, "status":state})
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
                        emit({"id":seq,"result":{"turn":{"id":native_turn,"status":"inProgress","startedAt":1700000000}}})
                        mark(1, lambda: command("item/started", "literal-shell", "shell", "inProgress"))
                        mark(2, lambda: (command("item/completed", "literal-shell", "shell", "completed"),
                                         command("item/started", "commandless", "", "inProgress")))
                        mark(3, lambda: (command("item/completed", "commandless", "", "completed"),
                                         notify("item/agentMessage/delta", itemId="final", delta="Only the synthetic display receipts were returned."),
                                         notify("item/completed", item={"id":"final","type":"agentMessage","text":"Only the synthetic display receipts were returned.","phase":"final_answer"}),
                                         notify("turn/completed", turn={"id":native_turn,"status":"completed"})))
                    elif seq is not None:
                        emit({"id":seq,"result":{}})
                """);
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:" + project, root.FullName);
            var thread = store.CreateThread(project, "Fixture", "Commandless owned receipts", selection);
            var other = store.CreateThread(project, "Fixture", "Untouched peer", selection);
            store.AppendTurn(other.ThreadId, "Peer prompt", "Peer answer.", selection);
            store.WriteComposerDraft(other.ThreadId, "untouched peer draft");
            var peer = JsonSerializer.Serialize(observer.GetThread(other.ThreadId), LiberCodeJsonContext.Default.ThreadRecord);
            var peerDraft = observer.ReadComposerDraftWriteGuard(other.ThreadId);
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(candidate => candidate.ThreadId == thread.ThreadId);
            var main = window = new MainWindow { DataContext = vm, Width = 1200, Height = 880 };
            var timeline = main.FindControl<MessagesTimeline>("Timeline")!;
            main.Show(); main.Activate(); Pump(270);
            Require(main.IsActive && timeline.IsEffectivelyVisible && ReferenceEquals(timeline.DataContext, vm) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveTurns.Count == 0 && PeerUnchanged(),
                "actual ordinary local target and untouched peer are mounted before the synthetic receipt route");
            vm.ComposerText = prompt;
            Pump(100);
            var send = main.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Name == "PrimarySendButton" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
            Press(send, "physical local Composer submit to the already admitted inert fixture only");
            Advance(1, () => vm.IsActiveThreadRunning && vm.ActiveTurns.LastOrDefault()?.VisibleActivities.Count == 2 && Header() is not null);
            var turn = vm.ActiveTurns.Last();
            var notice = turn.VisibleActivities[0];
            var literal = turn.VisibleActivities[1];
            var noticeRecord = notice.Item;
            Require(noticeRecord is { Kind: ActivityKind.Tool, Lifecycle: TurnActivityLifecycle.Unknown } &&
                noticeRecord.Title is ("Runtime permissions" or "运行权限") &&
                noticeRecord.Detail is ("Codex runs workspace actions automatically and asks you to confirm required approvals." or
                    "Codex 自动运行工作区内的操作，提供方要求的审批由你确认。") &&
                vm.ActiveThread is { RuntimeMode: RuntimeMode.Auto } owner && owner.InteractionMode != InteractionMode.Plan,
                "the actual ordinary Auto Codex startup permission notice is a distinct passive leading row");
            var header = Header() ?? throw new InvalidOperationException("Missing actual first work-group header.");
            var group = header.DataContext as TurnActivityGroupViewModel
                ?? throw new InvalidOperationException("Missing actual first owner group.");
            Require(OwnsTurn() && group.Entries.Count == 2 && ReferenceEquals(group.Entries[0], notice) &&
                ReferenceEquals(group.Entries[1], literal) && group.HasLiveHeader && group.IsLiveTail && !group.IsExpanded &&
                group.HeaderLabel is ("Running shell" or "正在运行 shell") &&
                ProgramLabel(group, "RunningGroupProgram", "shell") &&
                AutomationProperties.GetName(header) is ("Running shell" or "正在运行 shell"),
                "actual first collapsed group includes the exact startup notice and named literal-shell live stand-in");
            Press(header, "physical disclosure of the first exact native live group");
            WaitFor(() => group.IsExpanded && ReferenceEquals(Header()?.DataContext, group) &&
                ProgramLabel(literal, "RunningActivityProgram", "shell") &&
                Caption(timeline, notice, "Runtime permissions", "运行权限"),
                "actual original permission notice and literal shell running program row are mounted");
            Require(OwnsTurn() && ReferenceEquals(notice.Item, noticeRecord) &&
                literal.Item is { Kind: ActivityKind.Command, Title: "shell", Lifecycle: TurnActivityLifecycle.Running } &&
                literal.RunningProgram == "shell" && literal.RowLabel is ("Running shell" or "正在运行 shell") && PeerUnchanged(),
                "literal shell control remains named, selected source is not an absent command");
            Press(header, "collapse the same actual first live group");
            WaitFor(() => !group.IsExpanded && ReferenceEquals(Header()?.DataContext, group),
                "same exact notice/literal group retains its physical disclosure owner");
            using (var wire = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile.FullName, "actual-prompt.json"))))
            {
                var items = wire.RootElement.EnumerateArray().ToArray();
                Require(items is [var item] && item.GetProperty("type").GetString() == "text" &&
                    item.GetProperty("text").GetString() == prompt,
                    "the exact one synthetic prompt reached the existing local route");
            }
            Console.WriteLine("Native commandless 729 preflight: actual literal shell running caption and exact inert prompt receipt.");

            Advance(2, () => OwnsTurn() && turn.VisibleActivities.Count == 3 &&
                turn.VisibleActivities[1].Item.Lifecycle == TurnActivityLifecycle.Completed &&
                turn.VisibleActivities[2].Item.Lifecycle == TurnActivityLifecycle.Running &&
                Header() is not null);
            var missing = turn.VisibleActivities[2];
            header = Header() ?? throw new InvalidOperationException("Missing actual work-group header.");
            Require(OwnsTurn() && ReferenceEquals(header.DataContext, group) &&
                ReferenceEquals(turn.VisibleActivities[0], notice) && ReferenceEquals(notice.Item, noticeRecord) &&
                ReferenceEquals(turn.VisibleActivities[1], literal) &&
                group.Entries.Count == 3 && ReferenceEquals(group.Entries[0], notice) &&
                ReferenceEquals(group.Entries[1], literal) && ReferenceEquals(group.Entries[2], missing) &&
                group.HasLiveHeader && group.IsLiveTail && !group.IsExpanded &&
                missing.Item.Kind == ActivityKind.Command && missing.Item.Id != literal.Item.Id &&
                missing.Item.Id != noticeRecord.Id && PeerUnchanged(),
                "actual original notice + completed literal + running empty-input activity share the same native work group; no duplicate row");
            Require(ExactReceipt(0, "item/started", "literal-shell", "shell", "inProgress") &&
                ExactReceipt(1, "item/completed", "literal-shell", "shell", "completed") &&
                ExactReceipt(2, "item/started", "commandless", "", "inProgress"),
                "exact owned wire source distinguishes literal shell from empty command even when legacy title aliases");
            var headerCaption = group.HeaderLabel;
            var headerProgram = group.RunningProgram;
            var actualHeaderGeneric = Caption(header, group, "Running command", "正在运行命令");
            var actualHeaderShell = ProgramLabel(group, "RunningGroupProgram", "shell") &&
                AutomationProperties.GetName(header) is ("Running shell" or "正在运行 shell");
            Press(header, "actual matching native live work group disclosure");
            WaitFor(() => group.IsExpanded && ReferenceEquals(Header()?.DataContext, group) &&
                Caption(timeline, notice, "Runtime permissions", "运行权限") &&
                (ProgramLabel(missing, "RunningActivityProgram", "shell") ||
                Caption(timeline, missing, "Running command", "正在运行命令")),
                "actual expanded running empty-command row is mounted under its exact owner");
            var actualRowGeneric = Caption(timeline, missing, "Running command", "正在运行命令");
            var actualRowShell = ProgramLabel(missing, "RunningActivityProgram", "shell");
            var rowCaption = missing.RowLabel;
            var rowProgram = missing.RunningProgram;
            var rawTitle = missing.Item.Title;
            var literalId = literal.Item.Id;
            var missingId = missing.Item.Id;
            Require(OwnsTurn() && group.IsExpanded && group.Entries.Count == 3 &&
                ReferenceEquals(group.Entries[0], notice) && ReferenceEquals(notice.Item, noticeRecord) &&
                ReferenceEquals(group.Entries[1], literal) && ReferenceEquals(group.Entries[2], missing) && PeerUnchanged(),
                "the physical disclosure preserves the same live activity and group owner");
            Press(header, "actual collapse of the same native work group");
            WaitFor(() => !group.IsExpanded && ReferenceEquals(Header()?.DataContext, group),
                "the same live group can be collapsed without rewriting activity source");

            Advance(3, () => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                observer.GetThread(thread.ThreadId)?.Turns.Count == 1 &&
                timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                    body.IsEffectivelyVisible && body.SourceText.Trim() == answer));
            var settled = observer.GetThread(thread.ThreadId)?.Turns.Single()
                ?? throw new InvalidOperationException("Missing durable synthetic turn.");
            Require(settled.UserMessage == prompt && settled.AssistantMarkdown == answer &&
                settled.Execution is { NativeSessionConfirmed: true, Status: ThreadStatus.Completed,
                    SessionId: "fixture-commandless-thread" } &&
                settled.Activities is [var storedNotice, var storedLiteral, var storedMissing] &&
                storedNotice == noticeRecord && storedNotice.Id == noticeRecord.Id &&
                storedLiteral.Id == literalId && storedMissing.Id == missingId &&
                storedLiteral.Kind == ActivityKind.Command && storedMissing.Kind == ActivityKind.Command &&
                storedLiteral.Title == "shell" && storedLiteral.Lifecycle == TurnActivityLifecycle.Completed &&
                storedMissing.Lifecycle == TurnActivityLifecycle.Completed &&
                ExactReceipt(3, "item/completed", "commandless", "", "completed") && PeerUnchanged(),
                "independent SQLite retains all three actual exact activity identities including untouched notice and ordinary completed answer, untouched peer and queue");
            Console.WriteLine($"Native commandless 729 diagnostic: title={rawTitle}, group={headerCaption}, groupProgram={headerProgram ?? "<null>"}, row={rowCaption}, rowProgram={rowProgram ?? "<null>"}, groupGeneric={actualHeaderGeneric}, rowGeneric={actualRowGeneric}.");
            if (rawTitle == "shell" && headerProgram == "shell" && rowProgram == "shell" &&
                headerCaption is ("Running shell" or "正在运行 shell") && rowCaption is ("Running shell" or "正在运行 shell") &&
                actualHeaderShell && actualRowShell && !actualHeaderGeneric && !actualRowGeneric)
                Console.WriteLine("Native commandless 729 exact omission: owned empty command is incorrectly rendered as literal shell in both actual row and group.");
            Require(headerProgram is null && rowProgram is null &&
                headerCaption is ("Running command" or "正在运行命令") &&
                rowCaption is ("Running command" or "正在运行命令") &&
                actualHeaderGeneric && actualRowGeneric && !actualHeaderShell && !actualRowShell,
                "frozen empty source command uses generic Running command on mounted live row and collapsed stand-in");
            Console.WriteLine("Native commandless 729 accepted: mounted generic live row and collapsed stand-in, literal shell positive, exact source and durable receipt.");

            bool OwnsTurn() => main.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                ReferenceEquals(vm.ActiveTurns.LastOrDefault(), turn) && turn.IsLive;
            Button? Header() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") &&
                button.DataContext is TurnActivityGroupViewModel);
            bool ProgramLabel(object owner, string name, string value) =>
                timeline.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.IsEffectivelyVisible && block.Name == name && ReferenceEquals(block.DataContext, owner) && block.Text == value);
            static bool Caption(Control host, object owner, string en, string zh) =>
                host.GetVisualDescendants().OfType<WorkCaption>().Any(block => block.IsEffectivelyVisible &&
                    ReferenceEquals(block.DataContext, owner) && (block.Text == en || block.Text == zh));
            bool ExactReceipt(int index, string method, string id, string text, string state)
            {
                var frames = File.ReadAllLines(Path.Combine(profile.FullName, "emitted-receipts.jsonl"));
                if (index >= frames.Length) return false;
                using var parsed = JsonDocument.Parse(frames[index]);
                var frame = parsed.RootElement;
                var payload = frame.GetProperty("params");
                var item = payload.GetProperty("item");
                return frame.GetProperty("method").GetString() == method &&
                    payload.GetProperty("threadId").GetString() == "fixture-commandless-thread" &&
                    payload.GetProperty("turnId").GetString() == "fixture-commandless-turn" &&
                    item.GetProperty("id").GetString() == id && item.GetProperty("type").GetString() == "commandExecution" &&
                    item.GetProperty("command").GetString() == text && item.GetProperty("status").GetString() == state;
            }
            bool PeerUnchanged() => JsonSerializer.Serialize(observer.GetThread(other.ThreadId),
                LiberCodeJsonContext.Default.ThreadRecord) == peer &&
                observer.ReadComposerDraftWriteGuard(other.ThreadId) == peerDraft &&
                observer.ReadComposerQueue().Count == 0;
            void Advance(int step, Func<bool> projected)
            {
                File.WriteAllText(Path.Combine(profile.FullName, $"allow-{step}"), "");
                WaitFor(() => File.Exists(Path.Combine(profile.FullName, $"sent-{step}")) && projected(),
                    $"actual inert local fixture emitted and projected step {step}");
                Pump(145);
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView();
                Pump(80);
                var at = Center(button, main);
                Require(main.InputHitTest(at) is Avalonia.Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), reason + " exact physical hit");
                main.MouseMove(at); main.MouseDown(at, MouseButton.Left); main.MouseUp(at, MouseButton.Left);
                Pump(240);
            }
        }
        finally
        {
            for (var i = 1; i <= 3; i++) File.WriteAllText(Path.Combine(profile.FullName, $"allow-{i}"), "");
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
    }
}
