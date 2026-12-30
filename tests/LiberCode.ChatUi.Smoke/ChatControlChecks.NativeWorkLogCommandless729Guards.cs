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
    // Independent native display guards for the new exact owned explicit-empty
    // command start: missing command field, foreign native turn, unrelated tool,
    // duplicate literal/empty starts, and historical completion. No command executes.
    internal static void NativeWorkLogCommandless729Guards()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the existing offline native Codex fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "commandless-worklog-frozen729-guards";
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
                def notify(method, receipt_turn=native_turn, **fields):
                    frame = {"method": method, "params": {"threadId": native_thread, "turnId": receipt_turn, **fields}}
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
                        mark(2, lambda: (command("item/started", "literal-shell", "", "inProgress"),
                                         notify("item/started", "foreign-native-turn", item={"id":"foreign-empty","type":"commandExecution","command":"","status":"inProgress"}),
                                         notify("item/started", item={"id":"other-tool","type":"mcpToolCall","tool":"fixture_observation","server":"fixture","status":"inProgress"})))
                        mark(3, lambda: (command("item/completed", "literal-shell", "shell", "completed"),
                                         notify("item/completed", item={"id":"other-tool","type":"mcpToolCall","tool":"fixture_observation","server":"fixture","status":"completed"}),
                                         notify("item/started", item={"id":"missing-command","type":"commandExecution","status":"inProgress"})))
                        mark(4, lambda: (notify("item/completed", item={"id":"missing-command","type":"commandExecution","status":"completed"}),
                                         command("item/started", "empty-command", "", "inProgress")))
                        mark(5, lambda: (command("item/started", "empty-command", "", "inProgress"),
                                         notify("item/started", item={"id":"boundary-tool","type":"mcpToolCall","tool":"fixture_boundary","server":"fixture","status":"inProgress"})))
                        mark(6, lambda: (command("item/started", "empty-command", "shell", "inProgress"),
                                         command("item/started", "empty-command", "", "inProgress"),
                                         notify("item/completed", item={"id":"boundary-tool","type":"mcpToolCall","tool":"fixture_boundary","server":"fixture","status":"completed"})))
                        mark(7, lambda: (command("item/completed", "empty-command", "", "completed"),
                                         command("item/started", "incomplete-empty", "", "inProgress")))
                        mark(8, lambda: (notify("item/agentMessage/delta", itemId="final", delta="Only the synthetic display receipts were returned."),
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
            Require(ExactReceipt(0, "item/started", "literal-shell", "shell", "inProgress"),
                "the literal running control originates from an exact owned wire command");
            Console.WriteLine("Native commandless 729 guards preflight: exact mounted literal shell and startup notice, inert source receipt.");

            Advance(2, () => OwnsTurn() && turn.VisibleActivities.Count == 3 &&
                turn.VisibleActivities[2].Item.Title == "fixture_observation");
            var otherTool = turn.VisibleActivities[2];
            header = Header() ?? throw new InvalidOperationException("Missing actual guard group.");
            Require(ReferenceEquals(header.DataContext, group) && ReferenceEquals(group.Entries[0], notice) &&
                ReferenceEquals(notice.Item, noticeRecord) && ReferenceEquals(group.Entries[1], literal) &&
                ReferenceEquals(group.Entries[2], otherTool) && group.Entries.Count == 3 &&
                literal.Item is { Title: "shell", Kind: ActivityKind.Command, Lifecycle: TurnActivityLifecycle.Running } &&
                otherTool.Item is { Kind: ActivityKind.Tool, Lifecycle: TurnActivityLifecycle.Running } &&
                ExactReceipt(1, "item/started", "literal-shell", "", "inProgress") &&
                ExactReceipt(2, "item/started", "foreign-empty", "", "inProgress", nativeTurn: "foreign-native-turn"),
                "actual duplicate empty receipt cannot erase known literal shell, foreign turn cannot add a row, unrelated tool remains independent");
            Press(header, "physical disclosure for literal duplicate and unrelated tool guard");
            WaitFor(() => group.IsExpanded && ProgramLabel(literal, "RunningActivityProgram", "shell") &&
                Caption(timeline, otherTool, "fixture_observation", "fixture_observation"),
                "actual mounted literal shell remains named and unrelated tool remains unchanged");
            Require(literal.RunningProgram == "shell" && otherTool.RunningProgram is null && PeerUnchanged(),
                "duplicate/foreign wire does not alter actual command program or peer");
            Press(header, "collapse same guard group after literal and foreign controls");
            WaitFor(() => !group.IsExpanded && ReferenceEquals(Header()?.DataContext, group),
                "same literal/notice/tool group persists");

            Advance(3, () => OwnsTurn() && turn.VisibleActivities.Count == 4 &&
                literal.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                otherTool.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                turn.VisibleActivities[3].Item.Lifecycle == TurnActivityLifecycle.Running);
            var absent = turn.VisibleActivities[3];
            header = Header() ?? throw new InvalidOperationException("Missing absent-field group.");
            Require(ReferenceEquals(header.DataContext, group) && group.Entries.Count == 4 &&
                ReferenceEquals(group.Entries[3], absent) &&
                absent.Item is { Title: "shell", Kind: ActivityKind.Command, Lifecycle: TurnActivityLifecycle.Running } &&
                absent.RunningProgram == "shell" && group.RunningProgram == "shell" &&
                ProgramLabel(group, "RunningGroupProgram", "shell") &&
                ExactReceipt(6, "item/started", "missing-command", null, "inProgress"),
                "missing command property is not an explicitly empty string and retains original shell stand-in");
            Press(header, "physical disclosure for missing-field legacy command");
            WaitFor(() => group.IsExpanded && ProgramLabel(absent, "RunningActivityProgram", "shell"),
                "actual missing-field row retains legacy named fallback");
            Press(header, "collapse existing missing-field group");
            WaitFor(() => !group.IsExpanded && ReferenceEquals(Header()?.DataContext, group),
                "same missing-field group retains disclosure owner");
            Console.WriteLine("Native commandless 729 guards contrast: duplicate literal shell, foreign turn, unrelated tool and missing field preserve actual existing captions.");

            Advance(4, () => OwnsTurn() && turn.VisibleActivities.Count == 5 &&
                absent.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                turn.VisibleActivities[4].Item.Lifecycle == TurnActivityLifecycle.Running);
            var blank = turn.VisibleActivities[4];
            header = Header() ?? throw new InvalidOperationException("Missing exact blank group.");
            Require(ReferenceEquals(header.DataContext, group) && group.Entries.Count == 5 &&
                ReferenceEquals(group.Entries[4], blank) &&
                blank.Item is { Title: "shell", Kind: ActivityKind.Command, Lifecycle: TurnActivityLifecycle.Running } &&
                !blank.HasCommandText && blank.RunningProgram is null && group.RunningProgram is null &&
                group.HasLiveHeader && Caption(header, group, "Running command", "正在运行命令") &&
                ExactReceipt(8, "item/started", "empty-command", "", "inProgress"),
                "explicit empty owned first start admits only the actual generic command caption");
            Press(header, "physical disclosure for exact empty command guard");
            WaitFor(() => group.IsExpanded && Caption(timeline, blank, "Running command", "正在运行命令"),
                "actual exact empty row has generic caption and no fabricated command text");
            Press(header, "collapse exact blank guard group");
            WaitFor(() => !group.IsExpanded && ReferenceEquals(Header()?.DataContext, group),
                "same blank guard group retains ownership");

            Advance(5, () => OwnsTurn() && turn.VisibleActivities.Count == 6 &&
                turn.VisibleActivities[5].Item.Title == "fixture_boundary");
            var boundary = turn.VisibleActivities[5];
            header = Header() ?? throw new InvalidOperationException("Missing duplicate blank guard group.");
            Require(ReferenceEquals(header.DataContext, group) && group.Entries.Count == 6 &&
                ReferenceEquals(group.Entries[4], blank) && ReferenceEquals(group.Entries[5], boundary) &&
                blank.Item is { Title: "shell", Lifecycle: TurnActivityLifecycle.Running } &&
                !blank.HasCommandText && blank.RunningProgram is null &&
                ExactReceipt(9, "item/started", "empty-command", "", "inProgress"),
                "actual later unrelated boundary proves duplicate explicit-empty receipt did not restore a fake shell title");
            Press(header, "physical disclosure after exact duplicate empty receipt and later boundary");
            WaitFor(() => group.IsExpanded && Caption(timeline, blank, "Running command", "正在运行命令") &&
                Caption(timeline, boundary, "fixture_boundary", "fixture_boundary"),
                "actual empty row remains generic and later unrelated tool retains its own label");
            Require(ReferenceEquals(notice.Item, noticeRecord) && PeerUnchanged(),
                "all exact live controls preserve original startup notice and peer");
            Advance(6, () => OwnsTurn() && turn.VisibleActivities.Count == 6 &&
                boundary.Item.Lifecycle == TurnActivityLifecycle.Completed);
            Require(group.IsExpanded && ReferenceEquals(group.Entries[4], blank) && blank.Item.Title == "shell" &&
                blank.RunningProgram == "shell" && blank.HasCommandText &&
                ExactReceipt(11, "item/started", "empty-command", "shell", "inProgress") &&
                ExactReceipt(12, "item/started", "empty-command", "", "inProgress"),
                "contradictory actual literal clarification retires generic receipt and later duplicate empty cannot reactivate it");
            WaitFor(() => ProgramLabel(blank, "RunningActivityProgram", "shell"),
                "actual clarified row restores literal program despite subsequent duplicate");
            Press(header, "collapse clarified group before incomplete settlement control");
            WaitFor(() => !group.IsExpanded && ReferenceEquals(Header()?.DataContext, group),
                "same current group collapses before incomplete command");
            Advance(7, () => OwnsTurn() && turn.VisibleActivities.Count == 7 &&
                blank.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                boundary.Item.Lifecycle == TurnActivityLifecycle.Completed &&
                turn.VisibleActivities[6].Item.Lifecycle == TurnActivityLifecycle.Running);
            var incomplete = turn.VisibleActivities[6];
            header = Header() ?? throw new InvalidOperationException("Missing incomplete-command group.");
            Require(ReferenceEquals(header.DataContext, group) && group.Entries.Count == 7 &&
                ReferenceEquals(group.Entries[6], incomplete) && incomplete.Item.Title == "shell" &&
                incomplete.RunningProgram is null && !incomplete.HasCommandText && group.HasLiveHeader &&
                Caption(header, group, "Running command", "正在运行命令") &&
                ExactReceipt(15, "item/started", "incomplete-empty", "", "inProgress"),
                "incomplete explicit empty command is generic while live but keeps original authoritative shell title");
            Press(header, "physical disclosure of exact incomplete command");
            WaitFor(() => group.IsExpanded && Caption(timeline, incomplete, "Running command", "正在运行命令"),
                "actual incomplete empty row has generic live caption before settlement");
            var ids = turn.VisibleActivities.Select(row => row.Item.Id).ToArray();

            Advance(8, () => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                observer.GetThread(thread.ThreadId)?.Turns.Count == 1 &&
                timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                    body.IsEffectivelyVisible && body.SourceText.Trim() == answer));
            var settled = observer.GetThread(thread.ThreadId)?.Turns.Single()
                ?? throw new InvalidOperationException("Missing durable guard turn.");
            Require(settled.UserMessage == prompt && settled.AssistantMarkdown == answer &&
                settled.Execution is { NativeSessionConfirmed: true, Status: ThreadStatus.Completed,
                    SessionId: "fixture-commandless-thread" } &&
                settled.Activities.Select(row => row.Id).SequenceEqual(ids) &&
                settled.Activities is [var storedNotice, var storedLiteral, var storedTool, var storedAbsent, var storedBlank,
                    var storedBoundary, var storedIncomplete] &&
                storedNotice == noticeRecord && storedLiteral.Title == "shell" && storedAbsent.Title == "shell" &&
                storedBlank.Title == "shell" && storedTool.Title == "fixture_observation" &&
                storedBoundary.Title == "fixture_boundary" && storedIncomplete.Title == "shell" &&
                settled.Activities.Skip(1).Take(5).All(row => row.Lifecycle == TurnActivityLifecycle.Completed) &&
                storedIncomplete.Lifecycle == TurnActivityLifecycle.Running &&
                ExactReceipt(14, "item/completed", "empty-command", "", "completed") && PeerUnchanged(),
                "independent SQLite retains ordinary fallback shell even without item/completed, all seven identities and untouched notice/peer");
            WaitFor(() => !turn.IsLive && turn.VisibleActivities.Count == 7 &&
                turn.VisibleActivities[4].Item.Title == "shell" && turn.VisibleActivities[4].Item.Lifecycle == TurnActivityLifecycle.Completed &&
                turn.VisibleActivities[4].RowLabel == "shell" && turn.VisibleActivities[6].Item.Title == "shell" &&
                turn.VisibleActivities[6].RunningProgram == "shell" && turn.VisibleActivities[6].HasCommandText &&
                !group.HasLiveHeader,
                "actual historical work model retires generic live caption even on incomplete row and restores original shell display");
            if (!turn.ShowWorkDetails)
            {
                var completedHeader = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.Name == "TurnWorkHeader" && button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, turn));
                Press(completedHeader, "physical disclosure of same historical native turn");
            }
            WaitFor(() => Header() is not null && ReferenceEquals(Header()?.DataContext, group),
                "actual historical group remounts same owner");
            if (!group.IsExpanded) Press(Header()!, "physical disclosure of same historical native work group");
            WaitFor(() => group.IsExpanded && Caption(timeline, blank, "shell", "shell") &&
                ProgramLabel(incomplete, "RunningActivityProgram", "shell"),
                "actual mounted historical completed and incomplete command captions are original legacy display");
            Console.WriteLine("Native commandless 729 guards accepted: literal/foreign/missing/unrelated controls, duplicate explicit-empty, historical fallback and exact durable identities.");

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
            bool ExactReceipt(int index, string method, string id, string? text, string state,
                string nativeTurn = "fixture-commandless-turn")
            {
                var frames = File.ReadAllLines(Path.Combine(profile.FullName, "emitted-receipts.jsonl"));
                if (index >= frames.Length) return false;
                using var parsed = JsonDocument.Parse(frames[index]);
                var frame = parsed.RootElement;
                var payload = frame.GetProperty("params");
                var item = payload.GetProperty("item");
                return frame.GetProperty("method").GetString() == method &&
                    payload.GetProperty("threadId").GetString() == "fixture-commandless-thread" &&
                    payload.GetProperty("turnId").GetString() == nativeTurn &&
                    item.GetProperty("id").GetString() == id && item.GetProperty("type").GetString() == "commandExecution" &&
                    (text is null ? !item.TryGetProperty("command", out _) :
                        item.TryGetProperty("command", out var command) && command.GetString() == text) &&
                    item.GetProperty("status").GetString() == state;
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
            for (var i = 1; i <= 8; i++) File.WriteAllText(Path.Combine(profile.FullName, $"allow-{i}"), "");
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
    }
}
