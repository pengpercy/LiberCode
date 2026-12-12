using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClaudeTitleSync()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string nativeId = "70cd36ea-804c-4d12-aaa1-cee2312067e8", projectId = "claude-title-sync", renamed = "Renamed title";
        var root = Directory.CreateTempSubdirectory("libercode-native-claude-title-");
        var working = root.CreateSubdirectory("work");
        var profile = working.CreateSubdirectory("profile");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            var binary = Path.Combine(root.FullName, "claude-inert-title-fixture");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, os, pathlib, sys
                args = sys.argv[1:]
                if '--version' in args:
                    print('2.1.81 (fixture)', flush=True)
                    raise SystemExit(0)
                root = pathlib.Path.cwd()
                assert pathlib.Path(os.environ['CLAUDE_CONFIG_DIR']) == root / 'profile'
                native = '70cd36ea-804c-4d12-aaa1-cee2312067e8'
                resume = args[args.index('--resume') + 1] if '--resume' in args else None
                assert resume is None or resume == native
                assert args.count('--resume') <= 1
                pid = os.getpid()
                started = False
                def emit(kind, **fields):
                    print(json.dumps(dict(type=kind, session_id=native, **fields)), flush=True)
                def observe(kind, **fields):
                    with (root / 'wire.ndjson').open('a') as f:
                        f.write(json.dumps(dict(kind=kind, pid=pid, **fields))+'\n')
                def ack(req, result):
                    emit('control_response', response={'subtype':'success','request_id':req,'response':result})
                for line in sys.stdin:
                    msg = json.loads(line)
                    req = msg.get('request_id')
                    if req == 'composer':
                        ack(req, {'commands':[]})
                        raise SystemExit(0)
                    if req == 'libercode-initialize':
                        assert not started
                        started = True
                        observe('open', resume=resume)
                        emit('system', subtype='init')
                        ack(req, {})
                        continue
                    if req == 'libercode-model-settings':
                        ack(req, {})
                        continue
                    if msg.get('type') == 'control_request':
                        command = msg['request']
                        assert started and resume == native and req
                        assert command['subtype'] == 'rename_session'
                        observe('rename', request_id=req, title=command['title'], source=command['source'])
                        ack(req, {})
                        continue
                    assert started and msg['type'] == 'user'
                    observe('prompt', content=msg['message']['content'])
                    emit('result', subtype='success', is_error=False, result='Fixture reply')
                    raise SystemExit(0)
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            var selection = new ModelSelection("fixture-claude-title", ProviderDriverKind.Claude, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Claude", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{projectId}", working.FullName);
            var thread = store.CreateThread(projectId, "Fixture", "First title", selection, RuntimeMode.ApprovalRequired);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            window = new MainWindow { Width = 1180, Height = 850, DataContext = vm };
            window.Show();
            Pump(200);
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            string[] inputs = ["First explicit prompt", "Second explicit prompt", "Third explicit prompt", "Fourth explicit prompt"];
            Send(0);
            Send(1);
            using (var before = SqliteOrchestrationEngine.OpenCurrentSchema(db))
            {
                var saved = before.GetThread(thread.ThreadId)!;
                Require(saved.Title == "First title" && saved.Turns.Count == 2, "the original title and both native turns persist");
            }
            Require(ReadWire().All(frame => Kind(frame) != "rename"), "the first and unchanged second title do not trigger a provider rename");
            var header = window.FindControl<Button>("ConversationTitleButton")!;
            Require(header.IsEffectivelyVisible && header.IsEffectivelyEnabled, "the actual conversation header offers inline rename");
            var point = Center(header, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(120);
            var editor = window.FindControl<TextBox>("ConversationTitleEditor")!;
            Require(editor.IsEffectivelyVisible && editor.IsFocused && editor.Text == "First title", "the real editor uses the old title");
            editor.SelectAll();
            window.KeyTextInput(renamed);
            Pump(75);
            Require(editor.Text == renamed, "native title editor receives the new title");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Await(() => !editor.IsEffectivelyVisible && store.GetThread(thread.ThreadId)?.Title == renamed,
                "Enter commits the active conversation title in SQLite");
            Require(ReadWire().All(frame => Kind(frame) != "rename"), "editing the title alone does not send a provider request");
            Send(2);
            Send(3);

            var observed = ReadWire();
            var opens = observed.Where(frame => Kind(frame) == "open").ToArray();
            var pids = opens.Select(Pid).ToArray();
            Require(opens.Length == 4 && pids.Distinct().Count() == 4,
                "four explicit turns used four actual cold inert Claude processes");
            Require(opens[0].GetProperty("resume").ValueKind == JsonValueKind.Null &&
                opens.Skip(1).All(frame => frame.GetProperty("resume").GetString() == nativeId),
                "continuations retain the exact original native id");
            var prompts = observed.Where(frame => Kind(frame) == "prompt").ToArray();
            Require(prompts.Length == 4 && prompts.Select(Pid).SequenceEqual(pids) &&
                prompts.Select(frame => UserText(frame.GetProperty("content"))).SequenceEqual(inputs),
                "each original Composer input reaches exactly one native process and is unchanged");
            var renames = observed.Where(frame => Kind(frame) == "rename").ToArray();
            Require(renames.Length == 1 && Pid(renames[0]) == pids[2],
                "only the third turn pushes a native rename_session after the real title change");
            Require(renames[0].GetProperty("title").GetString() == renamed &&
                renames[0].GetProperty("source").GetString() == "host" &&
                renames[0].GetProperty("request_id").GetString() is { Length: > 0 } &&
                Array.FindIndex(observed, frame => Kind(frame) == "rename") <
                Array.FindIndex(observed, frame => Kind(frame) == "prompt" && Pid(frame) == pids[2]),
                "one exact host rename was correlated before the third authored input");
            using var final = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var savedFinal = final.GetThread(thread.ThreadId)!;
            Require(savedFinal.Title == renamed && savedFinal.Turns.Count == 4 &&
                savedFinal.Turns.All(t => t.Execution is
                    { Status: ThreadStatus.Completed, SessionId: nativeId, NativeSessionConfirmed: true }),
                "all four durable turns still belong to the original native conversation");
            var receipt = typeof(TurnExecutionInfo).GetProperty("ClaudeTitleSync")?.GetValue(savedFinal.Turns[2].Execution);
            Require(Equals(receipt?.GetType().GetProperty("LocalTitle")?.GetValue(receipt), renamed),
                "the exact acknowledged title baseline survives a fresh SQLite reader");

            void Send(int index)
            {
                vm.ComposerText = inputs[index];
                Pump(90);
                Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the real Composer Send accepts this authored prompt");
                Click(window!, send);
                Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling &&
                    store.GetThread(thread.ThreadId)?.Turns.Count == index + 1, $"explicit native Claude turn {index + 1} settles");
                Require(store.GetThread(thread.ThreadId)!.Turns[index].Execution is
                    { Status: ThreadStatus.Completed, SessionId: nativeId, NativeSessionConfirmed: true },
                    $"turn {index + 1} completed in the bound native session");
            }

            JsonElement[] ReadWire() => File.ReadAllLines(Path.Combine(working.FullName, "wire.ndjson")).Select(line =>
            {
                using var doc = JsonDocument.Parse(line);
                return doc.RootElement.Clone();
            }).ToArray();
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }
        static string? Kind(JsonElement frame) => frame.GetProperty("kind").GetString();
        static int Pid(JsonElement frame) => frame.GetProperty("pid").GetInt32();
        static string? UserText(JsonElement content) => content.ValueKind == JsonValueKind.String ? content.GetString() :
            content.EnumerateArray().Single(p => p.GetProperty("type").GetString() == "text").GetProperty("text").GetString();
        static void Await(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 9000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }
}
