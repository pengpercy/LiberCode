using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerDictationRetry()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-dictation-retry-smoke-");
        var spool = root.CreateSubdirectory("private");
        MainWindowViewModel? vm = null;
        Window? window = null;
        SettingsWindow? settings = null;
        try
        {
            var recorder = Stub("arecord", """
                #!/bin/sh
                cat "$0.pcm"
                printf '%s\n' captured >> "$0.calls"
                exec sleep 30
                """);
            var pcm = new byte[16_000];
            for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
            File.WriteAllBytes(recorder + ".pcm", pcm);
            var whisper = Stub("whisper-cli", """
                #!/bin/sh
                [ "$4" = "-" ] || exit 2
                printf '%s\n' "$6" >> "$0.languages"
                cat > "$0.latest"
                if [ ! -f "$0.first" ]; then
                    mv "$0.latest" "$0.first"
                    exit 1
                fi
                if [ -f "$0.fail-again" ]; then exit 1; fi
                cmp "$0.latest" "$0.first" || exit 73
                printf '%s\n' 'bonjour' > "${10}.txt"
                """);
            var model = Path.Combine(root.FullName, "model.bin");
            File.WriteAllText(model, "synthetic offline model");
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("client.composer.voiceLanguage", "fr");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var first = store.CreateThread("fixture", "Fixture", "Own voice draft", selection);
            var second = store.CreateThread("fixture", "Fixture", "Other voice draft", selection);
            vm = new MainWindowViewModel(store) { ActiveThread = first };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetMethod("ConfigureComposerMedia", hidden)!.Invoke(vm,
                [new ComposerMediaCapture(new(recorder, whisper, model), spool.FullName)]);
            vm.ComposerText = "Before";
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 980, Height = 650, Content = composer };
            window.Show();
            Pump(150);
            var mic = composer.FindControl<Button>("ComposerVoiceButton")!;
            var cancel = composer.FindControl<Button>("CancelComposerMedia")!;
            Require(Count(recorder + ".calls") == 0, "opening Composer does not touch the microphone");
            Click(window, mic);
            Await(() => vm.IsRecordingVoice && Count(recorder + ".calls") == 1, "the native mic click starts the inert recorder");
            vm.Settings.OpenPage("Chat");
            settings = new SettingsWindow { DataContext = vm.Settings };
            settings.Show();
            Pump(200);
            var languages = settings.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(combo =>
                combo.IsEffectivelyVisible && combo.DataContext is SettingRowViewModel row && row.Name == "本机听写语言");
            if (languages is not null)
            {
                languages.SelectedItem = "en"; // Exercise the real selectable setting and its persistence binding.
                Await(() => store.ReadSetting("client.composer.voiceLanguage") == "en",
                    "changing the actual Settings selection persists independently of the running capture");
            }
            settings.Close();
            settings = null;
            Pump(150);
            Click(window, mic);
            Await(() => !vm.IsComposerMediaActive && Count(whisper + ".languages") == 1, "the first exact local transcription failed");
            Require(File.ReadAllLines(whisper + ".languages").SequenceEqual(["fr"]),
                "dictation must latch French when recording starts, not auto or the later English choice");
            Require(languages is not null && vm.ComposerText == "Before" && cancel.IsEffectivelyVisible &&
                File.ReadAllBytes(whisper + ".first").AsSpan(44).SequenceEqual(pcm), "the full inert WAV is retained for explicit retry");
            Pump(120);
            Require(Count(whisper + ".languages") == 1, "no automatic retry runs in the background");
            Click(window, mic);
            Await(() => !vm.IsComposerMediaActive && vm.ComposerText == "Before bonjour", "the actual mic retry appends the transcript once");
            Require(Count(recorder + ".calls") == 1 && File.ReadAllLines(whisper + ".languages").SequenceEqual(["fr", "fr"]) &&
                File.ReadAllBytes(whisper + ".first").SequenceEqual(File.ReadAllBytes(whisper + ".latest")) &&
                !spool.EnumerateFileSystemInfos().Any() && store.GetThread(first.ThreadId)!.Turns.Count == 0,
                "retry does not re-record, switch language, leave a transcript file, or send the draft");

            File.WriteAllText(whisper + ".fail-again", "");
            Click(window, mic);
            Await(() => vm.IsRecordingVoice && Count(recorder + ".calls") == 2, "a new explicit recording uses the new preference");
            Pump(90);
            Click(window, mic);
            Await(() => !vm.IsComposerMediaActive && Count(whisper + ".languages") == 3, "the separate recording may fail independently");
            Require(File.ReadAllLines(whisper + ".languages").SequenceEqual(["fr", "fr", "en"]) && cancel.IsEffectivelyVisible,
                "the new English recording owns a different pending retry");
            vm.ActiveThread = second;
            Pump(100);
            Require(vm.ComposerText.Length == 0 && !cancel.IsEffectivelyVisible, "other drafts never receive the retained audio");
            vm.ActiveThread = first;
            Pump(100);
            Require(vm.ComposerText == "Before bonjour" && !cancel.IsEffectivelyVisible && Count(whisper + ".languages") == 3,
                "leaving the capture visit discards the retry permanently without resending or rewriting the original draft");

            string Stub(string name, string script)
            {
                var binary = Path.Combine(root.FullName, name);
                File.WriteAllText(binary, script);
                File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return binary;
            }
        }
        finally
        {
            settings?.Close();
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }
        static int Count(string file) => File.Exists(file) ? File.ReadAllLines(file).Length : 0;
        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 125 && !ready(); i++) Pump(30);
            Require(ready(), message);
        }
    }
}
