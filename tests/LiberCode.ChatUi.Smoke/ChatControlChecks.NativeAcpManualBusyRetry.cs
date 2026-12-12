using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAcpManualBusyRetry()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the opt-in local ACP stdio fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string native = "owned-v2-native-busy", initial = "Initial explicit message",
            follow = "Ordinary follow-up after completion";
        var root = Directory.CreateTempSubdirectory("libercode-acp-manual-busy-ui-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var binary = Path.Combine(root.FullName, "owned-acp");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, os, sys, time
                from pathlib import Path
                home = Path(__file__).parent
                session = "owned-v2-native-busy"
                first = "Initial explicit message"
                follow = "Ordinary follow-up after completion"
                def emit(**fields):
                    print(json.dumps(dict(jsonrpc="2.0", **fields)), flush=True)
                def update(**fields):
                    emit(method="session/update", params={"sessionId": session, "update": fields})
                for line in sys.stdin:
                    frame = json.loads(line)
                    method, rpc = frame.get("method"), frame.get("id")
                    params = frame.get("params", {})
                    if method == "initialize":
                        version = params.get("protocolVersion", 2)
                        if version == 1:
                            emit(id=rpc, result={"protocolVersion":1,"agentInfo":{"name":"fixture","version":"1"},"agentCapabilities":{"sessionCapabilities":{}}})
                        else:
                            emit(id=rpc, result={"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}})
                    elif method == "session/new":
                        emit(id=rpc, result={"sessionId":session})
                    elif method == "session/resume":
                        if params.get("sessionId") != session:
                            emit(id=rpc, error={"code":-32602,"message":"Unexpected inert session"}); continue
                        update(sessionUpdate="state_update",state="idle")
                        emit(id=rpc,result={"sessionId":session})
                    elif method == "session/prompt":
                        text = [p.get("text") for p in params.get("prompt", []) if p.get("type") == "text"]
                        with (home/"prompt-wire.ndjson").open("a") as wire:
                            wire.write(json.dumps({"pid":os.getpid(),"rpc":rpc,"session":params.get("sessionId"),
                                "key":params.get("idempotencyKey"),"text":text})+"\n")
                        if params.get("sessionId") != session or text not in ([first],[follow]):
                            emit(id=rpc,error={"code":-32602,"message":"Unexpected inert prompt"});continue
                        if text == [follow] and not (home/"busy-emitted").exists():
                            emit(id=rpc,error={"code":-32603,"message":"Agent is already processing. Use steer() or followUp() to queue messages, or wait for completion."})
                            (home/"busy-emitted").touch()
                            continue
                        if text == [follow]:
                            for _ in range(750):
                                if (home/"release-retry").exists(): break
                                time.sleep(0.02)
                            else: sys.exit(78)
                        msg = "initial-user" if text == [first] else "follow-user"
                        emit(id=rpc,result={"messageId":msg})
                        update(sessionUpdate="user_message",messageId=msg)
                        update(sessionUpdate="state_update",state="running")
                        update(sessionUpdate="agent_message_chunk",messageId=msg+"-answer",content={"type":"text","text":"Fixture reply to "+text[0]})
                        update(sessionUpdate="state_update",state="idle",stopReason="end_turn")
                    elif rpc is not None:
                        emit(id=rpc,result={})
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var file = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(file);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var selection = new ModelSelection("fixture-acpv2-busy", ProviderDriverKind.AcpRegistry, "default", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline ACP", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: root.FullName, AcpV2Preview: true));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:acp-busy-fixture", root.FullName);
            var thread = store.CreateThread("acp-busy-fixture", "Fixture", "ACP manual retry", selection, RuntimeMode.FullAccess);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var registry = (AcpClientDriver)((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[selection.Driver];
            var clock = new NativeAcpManualRetryClock();
            // The real registry driver and entire wire path remain intact.
            typeof(AcpClientDriver).GetProperty("PreviewBusyRetryTimeProvider", hidden)?.SetValue(registry, clock);
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = vm };
            var owner = window = new Window { Width = 1050, Height = 700, Content = composer };
            owner.Show();
            Pump(160);
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;

            Send(initial);
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && Rows().Count == 1,
                "the first explicit message completes in the real local ACP transport");
            var baseline = Rows().Single();
            Require(baseline.Execution is { NativeSessionConfirmed: true, SessionId: native, Status: ThreadStatus.Completed } &&
                Wire().Length == 1, "the native first turn establishes this same persisted session");
            Send(follow);
            Await(() => File.Exists(Path.Combine(root.FullName, "busy-emitted")) && Wire().Length == 2,
                "one more actual Composer click sends the ordinary follow-up and receives the exact busy refusal");
            Await(() => clock.Armed, "one explicit native Follow-up must settle after the agent's exact correlated preaccept busy refusal");
            Require(clock.Delay == TimeSpan.FromMinutes(1) && Wire().Length == 2 && observer.ReadComposerQueue().Count == 0,
                "the automatic delay is one minute, with no extra wire prompt or application queue before it");
            File.WriteAllText(Path.Combine(root.FullName, "release-retry"), "");
            clock.Fire();
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && Rows().Count == 2,
                "the one originally authored follow-up settles without another user click");
            var requests = Wire();
            Require(requests.Length == 3 && requests.Select(Prompt).SequenceEqual([initial, follow, follow]) &&
                requests.All(frame => frame.GetProperty("session").GetString() == native) &&
                requests[1].GetProperty("rpc").GetInt32() == 3 && requests[2].GetProperty("rpc").GetInt32() == 7 &&
                requests[1].GetProperty("key").GetString() == requests[2].GetProperty("key").GetString() &&
                requests[1].GetProperty("pid").GetInt32() == requests[2].GetProperty("pid").GetInt32(),
                "the actual transport preserves exact session, process, prompt and logical key and changes only retry correlation");
            Require(Rows()[0].TurnId == baseline.TurnId && Rows()[1].UserMessage == follow &&
                Rows()[1].Execution is { Status: ThreadStatus.Completed, SessionId: native } &&
                observer.ReadComposerQueue().Count == 0 && vm.ComposerText == "",
                "SQLite keeps both explicit turns exactly once, without a third turn or replayable input");

            IReadOnlyList<ChatTurnRecord> Rows() => observer.GetThread(thread.ThreadId)!.Turns;
            JsonElement[] Wire()
            {
                var path = Path.Combine(root.FullName, "prompt-wire.ndjson");
                return !File.Exists(path) ? [] : File.ReadLines(path).Where(line => line.EndsWith('}')).Select(line =>
                {
                    using var doc = JsonDocument.Parse(line);
                    return doc.RootElement.Clone();
                }).ToArray();
            }
            void Send(string body)
            {
                input.Focus();
                input.SelectAll();
                owner.KeyTextInput(body);
                Await(() => input.Text == body && vm.ComposerText == body &&
                    send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the real native Composer captures and can send the exact authored message");
                Click(owner, send);
            }
            static string? Prompt(JsonElement frame) => frame.GetProperty("text")[0].GetString();
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 420 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }

    private sealed class NativeAcpManualRetryClock : TimeProvider
    {
        private NativeAcpManualRetryTimer? _timer;
        internal TimeSpan Delay { get; private set; }
        internal bool Armed => Volatile.Read(ref _timer) is not null;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delay = dueTime;
            var timer = new NativeAcpManualRetryTimer(callback, state);
            Volatile.Write(ref _timer, timer);
            return timer;
        }
        internal void Fire() => Volatile.Read(ref _timer)!.Fire();
    }

    private sealed class NativeAcpManualRetryTimer(TimerCallback callback, object? state) : ITimer
    {
        private int _retired;
        public bool Change(TimeSpan dueTime, TimeSpan period) => Volatile.Read(ref _retired) == 0;
        internal void Fire()
        {
            if (Interlocked.Exchange(ref _retired, 1) == 0) callback(state);
        }
        public void Dispose() => Interlocked.Exchange(ref _retired, 1);
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
