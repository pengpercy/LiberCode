using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAcpPreviewOwnedTerminalOutput()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the inert local ACP stdio fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string title = "pnpm test";
        const string author = "Display only the accepted inert terminal output";
        const string native = "owned-v2-terminal-session";
        const string first = "first line\n", final = "first line\nsecond line é\n";
        using var cleanup = new AcpOutputTestFolder();
        var root = cleanup.Path;
        MainWindowViewModel? vm = null;
        Window? window = null;
        string At(string file) => System.IO.Path.Combine(root, file);
        try
        {
            var binary = At("inert-acp");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import base64, json, sys, time
                from pathlib import Path
                base=Path(__file__).parent
                owner="owned-v2-terminal-session"
                terminal="terminal-1"
                prompt="owned-echo"
                expected="Display only the accepted inert terminal output"
                def emit(**fields):
                    print(json.dumps(dict(jsonrpc="2.0",**fields)),flush=True)
                def update(session=owner,**fields):
                    emit(method="session/update",params={"sessionId":session,"update":fields})
                def encode(data):
                    return base64.b64encode(data).decode("ascii")
                def wait(name):
                    cutoff=time.monotonic()+20
                    while not (base/name).exists():
                        if time.monotonic()>cutoff: raise TimeoutError(name)
                        time.sleep(.02)
                for line in sys.stdin:
                    request=json.loads(line)
                    method,rpc=request.get("method"),request.get("id")
                    params=request.get("params",{})
                    if method=="initialize":
                        assert params["protocolVersion"]==2
                        emit(id=rpc,result={"protocolVersion":2,"info":{"name":"inert terminal fixture","version":"1"},
                                            "capabilities":{"session":{}}})
                    elif method=="session/new":
                        emit(id=rpc,result={"sessionId":owner})
                    elif method=="session/prompt":
                        assert params["sessionId"]==owner
                        assert [p["text"] for p in params["prompt"] if p.get("type")=="text"]==[expected]
                        with (base/"wire").open("a") as f: f.write(expected+"\n")
                        # No terminal, shell command, or advertised working directory is opened.
                        update(sessionUpdate="user_message",messageId=prompt)
                        update(sessionUpdate="state_update",state="running")
                        update(sessionUpdate="terminal_update",terminalId="pre-ack",command="Discard this identity",
                               output={"data":encode(b"pre-ack-only")})
                        emit(id=rpc,result={"messageId":prompt})
                        update(sessionUpdate="agent_message_chunk",messageId="accepted-fixture",
                               content={"type":"text","text":"Inert provider acknowledged the prompt"})
                        update(sessionUpdate="terminal_output_chunk",terminalId="pre-ack",data=encode(b"still unowned"))
                        update(sessionUpdate="terminal_update",terminalId=terminal,command="pnpm test",cwd="/never-open-this",
                               output={"data":encode(b"first line\n")})
                        (base/"first-sent").touch()
                        wait("release-more")
                        update(session="foreign-session",sessionUpdate="terminal_output_chunk",terminalId=terminal,
                               data=encode(b"foreign-output"))
                        update(sessionUpdate="terminal_output_chunk",terminalId="unknown",
                               data=encode(b"orphan-output"))
                        update(sessionUpdate="terminal_output_chunk",terminalId=terminal,data=encode(b"second line "))
                        update(sessionUpdate="terminal_output_chunk",terminalId=terminal,data=encode(bytes([195])))
                        update(sessionUpdate="terminal_output_chunk",terminalId=terminal,data=encode(bytes([169,10])))
                        (base/"more-sent").touch()
                        wait("release-final")
                        update(sessionUpdate="terminal_update",terminalId=terminal,exitStatus={"exitCode":0})
                        update(sessionUpdate="terminal_output_chunk",terminalId=terminal,data=encode(b"late-output"))
                        update(sessionUpdate="state_update",state="idle",stopReason="end_turn")
                    elif rpc is not None:
                        emit(id=rpc,result={})
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var database = At("fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var selection = new ModelSelection("fixture-owned-terminal-v2", ProviderDriverKind.AcpRegistry, "default", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline ACP", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: root, AcpV2Preview: true));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            const string project = "acp-preview-owned-terminal-fixture";
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "ACP v2 owned terminal", selection, RuntimeMode.FullAccess);
            var current = vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(current.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(current.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(current, new[] { provider });
            current.ActiveThread = null;
            current.ActiveThread = current.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = current };
            var timeline = new MessagesTimeline { DataContext = current };
            var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            layout.Children.Add(timeline);
            Grid.SetRow(composer, 1);
            layout.Children.Add(composer);
            var owner = window = new Window { Width = 1050, Height = 880, Content = layout };
            owner.Show();
            Pump(160);
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            input.Focus();
            owner.KeyTextInput(author);
            Await(() => current.ComposerText == author && send.IsEffectivelyVisible && send.IsEffectivelyEnabled,
                "the real Composer accepts the exact owned message");
            Click(owner, send);
            Await(() => File.Exists(At("first-sent")) && current.IsActiveThreadRunning &&
                current.ActiveTurns.Any(item => item.Record.UserMessage == author &&
                    item.StreamingText.Contains("Inert provider acknowledged the prompt", StringComparison.Ordinal)),
                "the inert v2 transport acknowledges and renders the actual Composer prompt before checking the terminal");
            var model = current.ActiveTurns.Single(item => item.Record.UserMessage == author);
            Await(() => model.VisibleActivities.Any(item => item.Item is
                    { Kind: ActivityKind.Command, Title: title, CommandOutput: first }),
                "accepted ACP v2 owned terminal snapshot appears in the running native timeline");
            Await(() => Work() is not null, "the running owned terminal has the real work log surface");
            var work = Work()!;
            if (model.ShowWorkHeader && !model.IsWorkExpanded) Open(work.FindControl<Button>("TurnWorkHeader")!);
            Await(() => Rows().Length == 1 || Group() is not null,
                "the native work section shows the real activity or its disclosure group");
            if (Rows().Length == 0 && Group() is { DataContext: TurnActivityGroupViewModel { IsExpanded: false } } group)
                Open(group);
            Await(() => Rows().Length == 1, "the native work section shows the one owned terminal row");
            var rowId = ((TurnActivityViewModel)Rows().Single().DataContext!).Item.Id;
            Open(Rows().Single());
            Await(() => OutputButton() is not null, "the real native command output control becomes possible");
            var output = OutputButton()!;
            Require(output.DataContext is TurnActivityViewModel outputModel && outputModel.Item.Id == rowId,
                "the expanded native output button belongs to the same stable command row");
            var outputRow = (TurnActivityViewModel)output.DataContext!;
            if (!outputRow.IsOutputExpanded)
            {
                output.BringIntoView();
                Pump(120);
                Require(output.Focus() && output.IsFocused, "the real command output button can receive keyboard focus");
                owner.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                owner.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            }
            Await(() => outputRow.IsOutputExpanded, "the actual output button toggles its owning command disclosure");
            Await(() => Shows(first), "expanding the actual command output reveals the first snapshot");
            Require(observer.GetThread(thread.ThreadId)!.Turns.Count == 0, "no unfinished command has settled to SQLite");
            File.WriteAllText(At("release-more"), "yes");
            Await(() => File.Exists(At("more-sent")) && Shows(final),
                "the same expanded native row displays the accumulated chunks and split UTF-8");
            Pump(250);
            Require(Rows() is [{ DataContext: TurnActivityViewModel live }] && live.Item.Id == rowId &&
                live.Item.CommandOutput == final && live.Item.Lifecycle == TurnActivityLifecycle.Running &&
                model.VisibleActivities.Count(item => item.Item.Kind == ActivityKind.Command) == 1 && current.IsActiveThreadRunning,
                "foreign, pre-acknowledgement and unknown terminal frames do not create or replace the one running row");
            File.WriteAllText(At("release-final"), "yes");
            Await(() => !current.IsActiveThreadRunning && !current.IsActiveThreadSettling &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "the accepted local terminal ends in the real native v2 session");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var settled = reopened.GetThread(thread.ThreadId)!.Turns.Single();
            var commands = settled.Activities.Where(item => item.Kind == ActivityKind.Command).ToArray();
            Require(settled.UserMessage == author && settled.Execution is
                    { Status: ThreadStatus.Completed, NativeSessionConfirmed: true, SessionId: native } &&
                commands is [{ CommandOutput: final, CommandExitCode: 0, Lifecycle: TurnActivityLifecycle.Completed }] &&
                commands[0].Id == rowId && reopened.ReadComposerQueue().Count == 0 &&
                File.ReadAllLines(At("wire")).SequenceEqual([author]),
                "SQLite settles exactly that terminal once with exact bytes and exit code; a late output cannot alter it");

            TurnWorkLogView? Work() => timeline.GetVisualDescendants().OfType<TurnWorkLogView>()
                .FirstOrDefault(view => view.IsEffectivelyVisible &&
                    view.DataContext is ChatTurnViewModel item && item.Record.UserMessage == author);
            Button[] Rows() => Work()?.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("workStep") &&
                    button.DataContext is TurnActivityViewModel data && data.Item is { Kind: ActivityKind.Command, Title: title }).ToArray() ?? [];
            Button? Group() => Work()?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") &&
                    button.DataContext is TurnActivityGroupViewModel);
            Button? OutputButton() => Work()?.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workOutput"));
            bool Shows(string text) => Work()?.GetVisualDescendants().OfType<FindTextBlock>()
                .Any(control => control.IsEffectivelyVisible && control.Text == text) == true;
            void Open(Button button)
            {
                button.BringIntoView();
                Pump(80);
                Click(owner, button);
            }
        }
        finally
        {
            File.WriteAllText(At("release-more"), "yes");
            File.WriteAllText(At("release-final"), "yes");
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 450 && !ready(); i++) Pump(20);
            Require(ready(), message);
        }
    }

}
