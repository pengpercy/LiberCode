using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen 04c38fb7408178e2: two physical press/release cycles during one start.
    internal static void NativeComposerDictationHoldStartup()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The offline recorder fixture requires Linux.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string peerDraft = "Other must stay";
        var root = Directory.CreateTempSubdirectory("libercode-dictation-hold-");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            var spool = root.CreateSubdirectory("private");
            var recorder = Stub("arecord", """
                #!/bin/sh
                printf '%s\n' start >> "$0.calls"
                while [ ! -f "$0.release" ]; do sleep .03; done
                printf '%s\n' pcm-gate-open >> "$0.samples"
                cat "$0.pcm"
                printf '%s\n' emitted >> "$0.emitted"
                exec sleep 30
                """);
            var pcm = new byte[4096];
            for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
            File.WriteAllBytes(recorder + ".pcm", pcm);
            var whisper = Stub("whisper-cli", """
                #!/bin/sh
                [ "$4" = "-" ] || exit 4
                cat > /dev/null
                printf '%s\n' recognize >> "$0.calls"
                printf '%s\n' spoken > "${10}.txt"
                """);
            var model = Path.Combine(root.FullName, "model.bin");
            File.WriteAllText(model, "offline fixture");
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("client.composer.holdLocalDictation", "true");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var owner = store.CreateThread("fixture", "Fixture", "Dictation owner", selection);
            var other = store.CreateThread("fixture", "Fixture", "Other draft", selection);
            store.WriteComposerDraft(owner.ThreadId, "Before");
            store.WriteComposerDraft(other.ThreadId, peerDraft);
            var workspace = new MainWindowViewModel(store) { ActiveThread = owner, IsTerminalOpen = false };
            vm = workspace;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            typeof(MainWindowViewModel).GetMethod("ConfigureComposerMedia", hidden)!.Invoke(workspace,
                [new ComposerMediaCapture(new(recorder, whisper, model), spool.FullName)]);
            var host = new MainWindow { Width = 1100, Height = 760, DataContext = workspace };
            window = host;
            host.Show();
            host.Activate();
            Pump(170);
            var composer = host.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var mic = composer.FindControl<Button>("ComposerVoiceButton")!;
            Require(ReferenceEquals(mic.Command, workspace.ToggleVoiceCommand) && mic.IsEffectivelyVisible &&
                editor.IsEffectivelyVisible && host.IsActive && editor.Focus() && editor.Text == "Before",
                "an active mounted MainWindow owns the actual editor and microphone; only offline capture is configured");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text!.Length;

            // Establish the real recorder, microphone, and recognizer baseline
            // on both old and candidate builds before judging the keyboard route.
            File.WriteAllText(recorder + ".release", "");
            Click(host, mic);
            Await(() => Lines(recorder + ".calls") == 1 && Lines(recorder + ".emitted") == 1 && workspace.IsRecordingVoice,
                "real microphone pointer action launched the genuine local recorder and emitted useful PCM");
            Click(host, mic);
            Await(() => !workspace.IsComposerMediaActive && Lines(whisper + ".calls") == 1 &&
                store.ReadComposerDraft(owner.ThreadId) == "Before spoken" && editor.Text == "Before spoken",
                "the real ordinary second mic click finishes and inserts a persisted offline transcript");
            File.Delete(recorder + ".release");
            Require(editor.Focus() && editor.IsFocused && workspace.ActiveThread?.ThreadId == owner.ThreadId &&
                !workspace.IsTerminalOpen && !workspace.IsComposerMediaActive,
                "the same native editor and draft own keyboard input before the hold shortcut");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text!.Length;
            Console.WriteLine("Native dictation hold preflight: focused composer and actual offline mic/recognizer round-trip verified.");

            PressHold();
            Await(() => Lines(recorder + ".calls") == 2 && workspace.IsComposerMediaActive && !workspace.IsRecordingVoice &&
                Lines(recorder + ".samples") == 1,
                "W1070 red: the configured physical hold must start actual microphone preparation while first PCM is held.");
            ReleaseHold();
            Pump(70);
            PressHold();
            ReleaseHold();
            Pump(100);
            Require(editor.IsFocused && workspace.IsComposerMediaActive && !workspace.IsRecordingVoice &&
                Lines(recorder + ".calls") == 2 && Lines(recorder + ".samples") == 1 &&
                Lines(whisper + ".calls") == 1 && editor.Text == "Before spoken",
                "two physical releases with no PCM neither restart nor recognize prematurely");

            File.WriteAllText(recorder + ".release", "");
            Await(() => !workspace.IsComposerMediaActive && Lines(whisper + ".calls") == 2 &&
                editor.Text == "Before spoken spoken" && store.ReadComposerDraft(owner.ThreadId) == editor.Text,
                "first real PCM releases the pending hold exactly once and only the original SQLite draft gains the transcript");
            Pump(140);
            using var readback = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(Lines(recorder + ".calls") == 2 && Lines(recorder + ".samples") == 2 &&
                Lines(whisper + ".calls") == 2 && readback.ReadComposerDraft(owner.ThreadId) == "Before spoken spoken" &&
                readback.ReadComposerDraft(other.ThreadId) == peerDraft && readback.ListThreads().All(t => t.Turns.Count == 0) &&
                readback.ReadComposerQueue().Count == 0 && !spool.EnumerateFileSystemInfos().Any(),
                "one additional capture and one recognizer call, no sends or spill and no mutation of the peer draft");
            Console.WriteLine("Native dictation hold: two real physical presses during recorder preparation defer one finish until PCM.");

            void PressHold() => host.KeyPress(Key.D, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.D, "d");
            void ReleaseHold() => host.KeyRelease(Key.D, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.D, "d");
            string Stub(string name, string body)
            {
                var path = Path.Combine(root.FullName, name);
                File.WriteAllText(path, body);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return path;
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }

        static int Lines(string path) => File.Exists(path) ? File.ReadAllLines(path).Length : 0;
        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 120 && !ready(); i++) Pump(25);
            Require(ready(), message);
        }
    }
}
