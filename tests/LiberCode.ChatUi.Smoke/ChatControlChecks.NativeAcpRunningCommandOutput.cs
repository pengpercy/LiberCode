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
    internal static void NativeAcpRunningCommandOutput()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the inert local ACP stdio fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string title = "offline fixture command";
        const string author = "Use only the inert command result fixture";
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
                import json, sys, time
                from pathlib import Path
                base=Path(__file__).parent
                owner="owned-v1-output-session"
                tool="owned-local-output"
                expected="Use only the inert command result fixture"
                def emit(**fields):
                    print(json.dumps(dict(jsonrpc="2.0",**fields)),flush=True)
                def update(session=owner,**fields):
                    emit(method="session/update",params={"sessionId":session,"update":fields})
                def out(text):
                    return [{"type":"content","content":{"type":"text","text":text}}]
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
                        assert params["protocolVersion"]==1
                        emit(id=rpc,result={"protocolVersion":1,"agentCapabilities":{}})
                    elif method=="session/new":
                        emit(id=rpc,result={"sessionId":owner})
                    elif method=="session/prompt":
                        assert params["sessionId"]==owner
                        assert [p["text"] for p in params["prompt"] if p.get("type")=="text"]==[expected]
                        with (base/"wire").open("a") as f: f.write(expected+"\n")
                        update(sessionUpdate="tool_call",toolCallId=tool,title="offline fixture command",
                               kind="execute",status="in_progress")
                        update(sessionUpdate="tool_call_update",toolCallId=tool,kind="execute",status="in_progress",
                               content=out("tick-01"))
                        (base/"first-sent").touch()
                        wait("release-more")
                        update(session="other-session",sessionUpdate="tool_call_update",toolCallId=tool,kind="execute",
                               status="in_progress",content=out("foreign-output"))
                        for index in range(2,13):
                            update(sessionUpdate="tool_call_update",toolCallId=tool,kind="execute",status="in_progress",
                                   content=out(f"tick-{index:02d}"))
                        (base/"more-sent").touch()
                        wait("release-final")
                        update(sessionUpdate="tool_call_update",toolCallId=tool,kind="execute",status="completed",
                               content=out("fixture finished"))
                        update(sessionUpdate="agent_message_chunk",content={"type":"text","text":"Offline fixture complete"})
                        emit(id=rpc,result={"stopReason":"end_turn"})
                    elif rpc is not None:
                        emit(id=rpc,result={})
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var database = At("fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var selection = new ModelSelection("fixture-owned-acpv1", ProviderDriverKind.AcpRegistry, "default", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline ACP", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: root, AcpV2Preview: false));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            const string project = "acp-output-fixture";
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Command snapshots", selection, RuntimeMode.FullAccess);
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
            Await(() => File.Exists(At("first-sent")) && current.IsActiveThreadRunning && Work() is not null,
                "the inert v1 provider actually starts the local command before any assertions about output");
            var work = Work()!;
            var model = (ChatTurnViewModel)work.DataContext!;
            if (model.ShowWorkHeader && !model.IsWorkExpanded) Open(work.FindControl<Button>("TurnWorkHeader")!);
            Await(() => model.VisibleActivities.Any(item => item.Item is { Kind: ActivityKind.Command, Title: title }),
                "the admitted initial tool is present in the real timeline before checking its output");
            Await(() => Rows().Length == 1 || Group() is not null,
                "the native work section shows the real activity or its disclosure group");
            if (Rows().Length == 0 && Group() is { DataContext: TurnActivityGroupViewModel { IsExpanded: false } } group)
                Open(group);
            Await(() => Rows().Length == 1, "the native work section shows the existing owned command row");
            Await(() => Rows().SingleOrDefault()?.DataContext is TurnActivityViewModel a && a.Item.CommandOutput == "tick-01",
                "first typed ACP v1 execution snapshot appears on the running native command row");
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
            Await(() => Shows("tick-01"), "expanding the actual command output reveals the first text");
            Require(observer.GetThread(thread.ThreadId)!.Turns.Count == 0, "no unfinished command has settled to SQLite");
            File.WriteAllText(At("release-more"), "yes");
            Await(() => File.Exists(At("more-sent")) && Shows("tick-11"), "the same native row shows the eleventh typed snapshot");
            Pump(250);
            Require(Rows() is [{ DataContext: TurnActivityViewModel live }] && live.Item.Id == rowId && Shows("tick-11") && !Shows("tick-12") && !Shows("foreign-output") &&
                current.IsActiveThreadRunning, "a twelfth small update or unrelated session cannot replace the paced active row");
            File.WriteAllText(At("release-final"), "yes");
            Await(() => !current.IsActiveThreadRunning && !current.IsActiveThreadSettling &&
                observer.GetThread(thread.ThreadId)!.Turns.Count == 1, "the one admitted local command completes in the real native session");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var settled = reopened.GetThread(thread.ThreadId)!.Turns.Single();
            var commands = settled.Activities.Where(item => item.Kind == ActivityKind.Command).ToArray();
            Require(settled.UserMessage == author && settled.Execution is { Status: ThreadStatus.Completed } &&
                commands is [{ CommandOutput: "fixture finished", Lifecycle: TurnActivityLifecycle.Completed }] && commands[0].Id == rowId &&
                reopened.ReadComposerQueue().Count == 0 && File.ReadAllLines(At("wire")).SequenceEqual([author]),
                "SQLite retains one settled owned output and never executes or retries any advertised command");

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

    private sealed class AcpOutputTestFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("libercode-acp-output-native-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
