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
    // Frozen voice-input/controller.test.ts:204–217. Drive actual microphone
    // clicks and the local recording/transcription path, not a substituted command.
    internal static void NativeComposerDictationInsertion()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The offline recorder fixture requires Linux.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-dictation-insert-");
        MainWindowViewModel? closingWorkspace = null;
        Window? closingWindow = null;
        try
        {
            var spool = root.CreateSubdirectory("private");
            var recorder = Stub("arecord", """
                #!/bin/sh
                cat "$0.pcm"
                printf '%s\n' ready >> "$0.calls"
                exec sleep 30
                """);
            var pcm = new byte[16_000];
            for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
            File.WriteAllBytes(recorder + ".pcm", pcm);
            var whisper = Stub("whisper-cli", """
                #!/bin/sh
                [ "$4" = "-" ] || exit 4
                cat > /dev/null
                printf '%s\n' "$6" >> "$0.languages"
                if [ -f "$0.hold" ]; then
                    touch "$0.waiting"
                    while [ ! -f "$0.release" ]; do sleep .03; done
                fi
                case "$6" in
                    en) printf '%s\n' '"Oh Really"' ;;
                    de) printf '%s\n' Weitere ;;
                    ko) printf '%s\n' '검토해 주세요' ;;
                    ja) printf '%s\n' 'テストも' ;;
                    *) exit 5 ;;
                esac > "${10}.txt"
                """);
            var model = Path.Combine(root.FullName, "model.bin");
            File.WriteAllText(model, "offline fixture");
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            // Seed fixed, literal local settings like the separately mounted Settings witness.
            // The recognizer output is synthetic and never includes untrusted shell interpolation.
            store.WriteSetting("voice:custom-words", """[{"term":"O'Reilly","aliases":["\"Oh Really\""]}]""");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var first = store.CreateThread("fixture", "Fixture", "Dictation owner", selection);
            var other = store.CreateThread("fixture", "Fixture", "Other draft", selection);
            store.WriteComposerDraft(other.ThreadId, "Other must stay");
            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            closingWorkspace = vm;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetMethod("ConfigureComposerMedia", hidden)!.Invoke(vm,
                [new ComposerMediaCapture(new(recorder, whisper, model), spool.FullName)]);
            var language = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Chat")
                .Cards.SelectMany(card => card.Rows).Single(row => row.Name == "本机听写语言");
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 980, Height = 650, Content = composer };
            closingWindow = window;
            window.Show();
            window.Activate();
            Pump(170);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var mic = composer.FindControl<Button>("ComposerVoiceButton")!;
            Require(ReferenceEquals(mic.Command, vm.ToggleVoiceCommand) && mic.IsEffectivelyVisible,
                "the actual microphone binding uses the configured offline capture");
            var recordings = 0;

            foreach (var (locale, before, position, expected) in new[]
            {
                ("en", "Before", 6, "Before O'Reilly"),
                ("de", "Änderungen", 0, "Weitere Änderungen"),
                ("ko", "코드를", 3, "코드를 검토해 주세요"),
                ("ja", "修正キャッシュ", 7, "修正キャッシュテストも")
            })
            {
                Start(locale, before, position);
                Click(window, mic);
                Await(() => !vm.IsComposerMediaActive, "the second real mic click finishes offline transcription");
                Require(editor.Text == expected && vm.ComposerText == expected,
                    $"dictation must insert at the original {locale} caret: {vm.ComposerText}");
                Await(() => store.ReadComposerDraft(first.ThreadId) == expected, "the unsent result reaches the owned SQLite draft");
            }

            // A same-text revert is still a different edit revision. Prevent a
            // late transcript from overwriting that revision, even in the same thread.
            Start("de", "Änderungen", 0);
            Require(editor.Focus(), "the user resumes typing while the recorder is active");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
            window.KeyTextInput("X");
            Await(() => vm.ComposerText == "XÄnderungen", "native typing changes the draft while recording");
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            window.KeyRelease(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
            Await(() => vm.ComposerText == "Änderungen", "one native Undo brings back the same text but not the old revision");
            Click(window, mic);
            Await(() => !vm.IsComposerMediaActive, "the transcript finishes after the original revision is gone");
            Require(vm.ComposerText == "Änderungen" && editor.Text == vm.ComposerText &&
                vm.AttachmentFeedback is "草稿在听写期间已更改，转录未插入。请重新录音。" or
                    "The draft changed during dictation. The transcript was not inserted. Please record again.",
                "a changed and reverted draft is not overwritten and gives an explicit retry instruction");

            Start("de", "Draft before another window", 0);
            using (var rival = SqliteOrchestrationEngine.OpenCurrentSchema(database))
            {
                rival.WriteComposerDraft(first.ThreadId, "Saved in another window");
                Click(window, mic);
                Await(() => !vm.IsComposerMediaActive, "the in-flight recognition finishes after a concurrent durable edit");
                Require(rival.ReadComposerDraft(first.ThreadId) == "Saved in another window" &&
                    editor.Text == "Draft before another window" && RetryShown(),
                    "an exact saved-draft CAS never overwrites another window or pretends to insert");
            }

            File.WriteAllText(whisper + ".hold", "");
            Start("de", "Keep in the first draft", 0);
            Click(window, mic);
            Await(() => File.Exists(whisper + ".waiting") && vm.IsComposerMediaActive && !vm.IsRecordingVoice,
                "the offline transcriber is actually held before it can return a transcript");
            vm.ActiveThread = other;
            File.WriteAllText(whisper + ".release", "");
            Await(() => !vm.IsComposerMediaActive && editor.Text == "Other must stay",
                "changing visits cancels the held recognition without changing the other editor");
            vm.ActiveThread = first;
            Await(() => editor.Text == "Keep in the first draft" && store.ReadComposerDraft(first.ThreadId) == editor.Text,
                "the departed original draft also retains its own text");
            using (var readback = SqliteOrchestrationEngine.OpenCurrentSchema(database))
                Require(readback.ReadComposerDraft(other.ThreadId) == "Other must stay" &&
                    readback.ListThreads().All(t => t.Turns.Count == 0) && readback.ReadComposerQueue().Count == 0 &&
                    File.ReadAllLines(whisper + ".languages").SequenceEqual(["en", "de", "ko", "ja", "de", "de", "de"]) &&
                    !spool.EnumerateFileSystemInfos().Any(),
                    "nothing is sent, queued, spilled to disk, given another language or committed to the wrong draft");

            bool RetryShown() => vm.AttachmentFeedback is "草稿在听写期间已更改，转录未插入。请重新录音。" or
                "The draft changed during dictation. The transcript was not inserted. Please record again.";

            void Start(string locale, string text, int caret)
            {
                language.Value = locale;
                vm.ComposerText = text;
                Pump(80);
                Require(editor.Focus() && editor.Text == text && !vm.IsComposerMediaActive,
                    "the exact owned native draft is focused before recording");
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = caret;
                Click(window, mic);
                recordings++;
                Await(() => vm.IsRecordingVoice && Lines(recorder + ".calls") == recordings,
                    "the real microphone button starts the expected inert capture");
            }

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
            closingWindow?.Close();
            if (closingWorkspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(closingWorkspace, null);
            root.Delete(recursive: true);
        }

        static int Lines(string file) => File.Exists(file) ? File.ReadAllLines(file).Length : 0;
        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 125 && !ready(); i++) Pump(30);
            Require(ready(), message);
        }
    }
}
