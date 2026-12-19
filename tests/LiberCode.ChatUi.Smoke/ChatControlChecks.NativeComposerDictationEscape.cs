using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerDictationEscape()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The offline recorder fixture requires Linux.");

        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-dictation-escape";
        const string draft = "Keep the existing draft unchanged.";
        const string peerDraft = "Keep the other conversation's draft.";
        const string reply = "Needle is ordinary saved assistant text.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root;
        var scratch = root.CreateSubdirectory("private");
        var recorder = Stub("arecord", """
            #!/bin/sh
            cat "$0.pcm"
            printf '%s\n' "$$" >> "$0.calls"
            exec sleep 30
            """);
        var pcm = new byte[16_000];
        for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
        File.WriteAllBytes(recorder + ".pcm", pcm);
        var whisper = Stub("whisper-cli", """
            #!/bin/sh
            printf '%s\n' 'unexpected transcription' >> "$0.calls"
            cat > /dev/null
            printf '%s\n' 'Unexpected transcript' > "${10}.txt"
            """);
        var model = Path.Combine(root.FullName, "model.bin");
        File.WriteAllText(model, "offline fixture");
        var database = Path.Combine(root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, root.FullName);
        var main = store.CreateThread(project, "Fixture", "Owned dictation", Selection);
        var peer = store.CreateThread(project, "Fixture", "Other draft", Selection);
        var saved = store.AppendTurn(main.ThreadId, "Find a word", reply, Selection);
        store.WriteComposerDraft(main.ThreadId, draft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);

        var vm = new MainWindowViewModel(store)
        {
            ActiveThread = store.GetThread(main.ThreadId), IsTerminalOpen = false, IsRightPanelOpen = false
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        typeof(MainWindowViewModel).GetMethod("ConfigureComposerMedia", hidden)!.Invoke(vm,
            [new ComposerMediaCapture(new(recorder, whisper, model), scratch.FullName)]);
        var window = new MainWindow { Width = 1180, Height = 800, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var mic = composer.FindControl<Button>("ComposerVoiceButton")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var find = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => window.IsActive && editor.Text == draft && mic.IsEffectivelyVisible &&
                mic.Bounds.Width > 0 && ReferenceEquals(mic.Command, vm.ToggleVoiceCommand),
                "the actual MainWindow owns an offline capture with the unchanged persisted draft");

            var first = StartRecording(expected: 1);
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control, "f");
            WaitFor(() => vm.IsThreadFindOpen && find.IsEffectivelyVisible && find.IsFocused && vm.IsRecordingVoice,
                "real conversation Find takes keyboard focus while the actual local recording is still live");
            window.KeyTextInput("Needle");
            WaitFor(() => find.Text == "Needle" && vm.IsRecordingVoice && ProcessIsAlive(first),
                "the actual Find field holds its query while the synthetic PCM recorder is still active");
            Console.WriteLine("Native dictation Escape preflight: physical mic starts synthetic PCM and real Find owns keyboard focus.");

            Press(Key.Escape, PhysicalKey.Escape);
            Require(!vm.IsRecordingVoice && vm.IsThreadFindOpen && find.IsFocused && find.Text == "Needle",
                "W1197 red: Escape from real Find must stop owned dictation without closing Find");
            WaitFor(() => !vm.IsComposerMediaActive && !ProcessIsAlive(first) && DataIntact(),
                "the owned synthetic recorder is reaped without calling the fake transcriber or changing persisted draft");
            Press(Key.Escape, PhysicalKey.Escape);
            WaitFor(() => !vm.IsThreadFindOpen && DataIntact(),
                "second Escape without an active recorder restores normal conversation Find dismissal");

            var another = StartRecording(expected: 2);
            WaitFor(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled && send.Bounds.Width > 0,
                "the actual unsent composer action remains focusable while dictation is active");
            Require((send.Focus(NavigationMethod.Tab) || send.IsFocused) && send.IsFocused &&
                vm.IsRecordingVoice && ProcessIsAlive(another),
                "the actual Send button has keyboard focus but is not invoked while the second recorder runs");
            Press(Key.Escape, PhysicalKey.Escape);
            Require(!vm.IsRecordingVoice && send.IsFocused,
                "physical Escape with Send focused only cancels the owned recording and never sends");
            WaitFor(() => !vm.IsComposerMediaActive && !ProcessIsAlive(another) && DataIntact(),
                "second cancelled recording is reaped with no recognition, queue, draft or conversation writes");
            Console.WriteLine("Native dictation Escape accepted: focused Find and Send cancel owned offline capture without submitting.");

            int StartRecording(int expected)
            {
                Require((editor.Focus() || editor.IsFocused) && editor.Text == draft && !vm.IsComposerMediaActive,
                    "the exact existing draft owns the real input before recording");
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 5;
                var pointer = Center(mic, window);
                Require(window.InputHitTest(pointer) is Avalonia.Visual hit &&
                    (ReferenceEquals(hit, mic) || mic.IsVisualAncestorOf(hit)), "the actual microphone owns the pointer");
                Click(window, mic);
                WaitFor(() => vm.IsRecordingVoice && ReadRecorder().Length == expected,
                    "a physical microphone click starts the correct synthetic native recording");
                var pid = int.Parse(ReadRecorder()[^1], CultureInfo.InvariantCulture);
                Require(ProcessIsAlive(pid) && DataIntact(), "the synthetic recorder is live and the stored text is still exact");
                return pid;
            }

            bool DataIntact() => vm.ActiveThread?.ThreadId == main.ThreadId && vm.ComposerText == draft &&
                editor.Text == draft && reader.ReadComposerDraft(main.ThreadId) == draft &&
                reader.ReadComposerDraft(peer.ThreadId) == peerDraft && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(main.ThreadId)?.Turns.SingleOrDefault() is { } existing &&
                existing.TurnId == saved.TurnId && existing.AssistantMarkdown == reply &&
                !File.Exists(whisper + ".calls");

            string[] ReadRecorder() => File.Exists(recorder + ".calls") ? File.ReadAllLines(recorder + ".calls") : [];
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None, string? text = null)
            {
                window.KeyPress(key, modifiers, physical, text);
                window.KeyRelease(key, modifiers, physical, text);
                Pump(130);
            }
        }
        finally
        {
            if (vm.CanCancelComposerMedia)
            {
                vm.CancelComposerMediaCommand.Execute(null);
                for (var pass = 0; pass < 20 && vm.IsComposerMediaActive; pass++) Pump(30);
            }
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }

        string Stub(string name, string body)
        {
            var path = Path.Combine(root.FullName, name);
            File.WriteAllText(path, body);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }

        static bool ProcessIsAlive(int pid) => Directory.Exists("/proc/" + pid.ToString(CultureInfo.InvariantCulture));
    }
}
