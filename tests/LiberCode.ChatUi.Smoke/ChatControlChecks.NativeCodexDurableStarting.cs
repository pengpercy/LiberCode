using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCodexDurableStarting()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string prompt = "Keep this ordinary Composer turn starting";
        var root = Directory.CreateTempSubdirectory("libercode-native-codex-startup-");
        var file = Path.Combine(root.FullName, "fixture.db");
        var profile = root.CreateSubdirectory("profile");
        var wire = Path.Combine(profile.FullName, "wire.ndjson");
        var release = Path.Combine(profile.FullName, "release");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var binary = Path.Combine(root.FullName, "codex-inert-fixture");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, os, sys, time
                from pathlib import Path
                home = Path(__file__).parent / "profile"
                legacy = any("mcp_servers.libercode.args=" in arg for arg in sys.argv)
                probe = os.environ.get("MISE_OFFLINE") == "1"
                def emit(message):
                    print(json.dumps(message, separators=(",", ":")), flush=True)
                for line in sys.stdin:
                    event = json.loads(line)
                    kind = event.get("method")
                    with (home / "wire.ndjson").open("a") as ledger:
                        ledger.write(json.dumps({"pid": os.getpid(), "legacy": legacy, "probe": probe, "frame": event}) + "\n")
                    seq = event.get("id")
                    if kind == "initialize":
                        if legacy:
                            for _ in range(500):
                                if (home / "release").exists():
                                    break
                                time.sleep(0.02)
                            else:
                                sys.exit(74)
                        emit({"id": seq, "result": {"userAgent": "fixture/0.155.0"}})
                    elif kind == "skills/list":
                        emit({"id": seq, "result": {"data": []}})
                    elif kind == "account/read":
                        emit({"id": seq, "result": {"account": {"type": "chatgpt"}}})
                    elif kind == "model/list":
                        emit({"id": seq, "result": {"data": []}})
                    elif kind == "thread/start":
                        emit({"id": seq, "result": {"thread": {"id": "startup-native-fixture"}}})
                    elif kind == "turn/start":
                        emit({"id": seq, "result": {"turn": {"id": "fixture-turn", "status": "inProgress", "startedAt": 1700000000}}})
                        emit({"method": "turn/completed", "params": {"threadId": "startup-native-fixture", "turn": {"id": "fixture-turn", "status": "completed"}}})
                """);
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var store = new SqliteOrchestrationEngine(file);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var selection = new ModelSelection("fixture-codex-start", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:startup-fixture", root.FullName);
            var thread = store.CreateThread("startup-fixture", "Fixture", "Native startup fixture", selection);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            // Make the exact fixture endpoint the ordinary active route, as in
            // the native manual-resume smoke; no existing local provider is used.
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 1050, Height = 700, Content = composer };
            window.Show();
            vm.ComposerText = prompt;
            Pump(140);
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the native Composer permits the fixture prompt");
            Click(window, send);
            try
            {
                Await(() => vm.IsActiveThreadRunning && LiveFrames().Any(frame =>
                    frame.GetProperty("legacy").GetBoolean() && Method(frame) == "initialize"),
                    "the native Composer reached the real Codex compatibility process");
            }
            catch (InvalidOperationException error)
            {
                var framesSeen = string.Join(", ", Frames().Select(frame =>
                    $"{Method(frame)}:legacy={frame.GetProperty("legacy")}:probe={frame.GetProperty("probe")}"));
                var record = observer.GetThread(thread.ThreadId)!.Turns.LastOrDefault();
                throw new InvalidOperationException($"Inert frames=[{framesSeen}]; running={vm.IsActiveThreadRunning}; " +
                    $"durableStatus={record?.Execution?.Status}; response={record?.AssistantMarkdown}; feedback={vm.AttachmentFeedback}", error);
            }
            var frames = LiveFrames();
            Require(frames.Length == 2 && !frames[0].GetProperty("legacy").GetBoolean() &&
                frames[1].GetProperty("legacy").GetBoolean() &&
                frames[0].GetProperty("pid").GetInt32() != frames[1].GetProperty("pid").GetInt32(),
                "no thread or prompt entered either process before the existing compatibility fallback");
            Require(observer.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "a compatibility retry is not finalized as Failed and does not append a fake chat turn");
            var read = typeof(SqliteOrchestrationEngine).GetMethod("ReadProviderStartup");
            var starting = read?.Invoke(observer, [thread.ThreadId]);
            Require(starting is not null, "the same native Composer run remains durably Starting during the real fallback");
            var type = starting!.GetType();
            var run = type.GetProperty("RunId")!.GetValue(starting) as string;
            Require(Guid.TryParseExact(run, "N", out _) && Equals(type.GetProperty("Attempt")!.GetValue(starting), 2) &&
                type.GetProperty("Phase")!.GetValue(starting)?.ToString() == "Starting",
                "a fresh connection sees the precise Starting attempt, not a separate run or a sent prompt");
            File.WriteAllText(release, "");
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && observer.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "releasing the inert handshake settles the original Composer run");
            var settled = observer.GetThread(thread.ThreadId)!.Turns.Single();
            Require(settled.UserMessage == prompt && settled.Execution?.ApplicationRunId == run &&
                settled.Execution?.Status == ThreadStatus.Completed && read!.Invoke(observer, [thread.ThreadId]) is null,
                "the terminal turn and receipt retire as the exact same application run");
            var sent = LiveFrames().Single(frame => Method(frame) == "turn/start").GetProperty("frame");
            Require(sent.GetProperty("params").GetProperty("input").EnumerateArray().Single().GetProperty("text").GetString() == prompt,
                "just one actual wire prompt is sent after fallback");
        }
        finally
        {
            File.WriteAllText(release, "");
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }

        JsonElement[] Frames() => !File.Exists(wire) ? [] : File.ReadLines(wire)
            .Where(line => line.EndsWith('}')).Select(line => { using var json = JsonDocument.Parse(line); return json.RootElement.Clone(); }).ToArray();
        JsonElement[] LiveFrames() => Frames().Where(frame => !frame.GetProperty("probe").GetBoolean()).ToArray();
        static string? Method(JsonElement value) => value.GetProperty("frame").TryGetProperty("method", out var m) ? m.GetString() : null;
        static void Await(Func<bool> ready, string message)
        {
            for (var elapsed = 0; elapsed < 9000 && !ready(); elapsed += 20) Pump(20);
            Require(ready(), message);
        }
    }
}
