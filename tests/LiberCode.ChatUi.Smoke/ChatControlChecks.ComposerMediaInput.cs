using System.Reflection;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void ComposerDeviceMediaInput()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("libercode-composer-device-smoke-");
        try
        {
            string Stub(string name, string script)
            {
                var path = Path.Combine(root.FullName, name);
                File.WriteAllText(path, script);
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return path;
            }

            var recorder = Stub("arecord", """
                #!/bin/sh
                cat "$0.pcm"
                touch "$0.active"
                exec sleep 30
                """);
            var pcm = new byte[16_000];
            for (var i = 1; i < pcm.Length; i += 2) pcm[i] = 16;
            File.WriteAllBytes(recorder + ".pcm", pcm);
            var whisper = Stub("whisper-cli", """
                #!/bin/sh
                [ "$4" = "-" ] || exit 1
                cat >/dev/null
                printf '%s\n' 'private local result' > "${10}.txt"
                """);
            var modelFile = Path.Combine(root.FullName, "model.bin");
            File.WriteAllText(modelFile, "stub model");
            var screen = Stub("screenshot", """
                #!/bin/sh
                [ "$1 $2" = '--area --file' ] || exit 1
                cp "$0.png" "$3"
                """);
            File.WriteAllBytes(screen + ".png", Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg=="));
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var engine = new InMemoryOrchestrationEngine();
            var first = engine.CreateThread("fixture", "Fixture", "Own media", selection);
            var second = engine.CreateThread("fixture", "Fixture", "Other draft", selection);
            var workspace = new MainWindowViewModel(engine, staticPreview: false) { ActiveThread = first };
            var media = new ComposerMediaCapture(new(recorder, whisper, modelFile, screen), Path.Combine(root.FullName, "private"));
            typeof(MainWindowViewModel).GetMethod("ConfigureComposerMedia", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, [media]);
            workspace.ComposerText = "Before";
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 900, Height = 540, Content = composer };
            window.Show();
            Pump(150);
            try
            {
                var mic = composer.FindControl<Button>("ComposerVoiceButton")!;
                var screenshot = composer.FindControl<Button>("ComposerScreenshotButton")!;
                var cancel = composer.FindControl<Button>("CancelComposerMedia")!;
                Require(!File.Exists(recorder + ".active"), "opening a composer never accesses the microphone");
                Click(window, mic);
                WaitFor(() => workspace.IsRecordingVoice && cancel.IsEffectivelyVisible && File.Exists(recorder + ".active"),
                    "explicit microphone click starts local capture");
                Pump(120);
                Click(window, mic);
                WaitFor(() => !workspace.IsComposerMediaActive, "second click stops and transcribes the WAV stream");
                Require(workspace.ComposerText == "Before private local result" &&
                    engine.GetThread(first.ThreadId)!.Turns.Count == 0,
                    "transcription only augments the unsent draft and is never automatically sent");
                Click(window, screenshot);
                WaitFor(() => !workspace.IsComposerMediaActive && workspace.Attachments.Count == 1,
                    "actual screenshot button imports the selected synthetic PNG into the draft");
                Require(workspace.Attachments[0].MimeType == "image/png" &&
                    engine.GetThread(first.ThreadId)!.Turns.Count == 0,
                    "screen capture uses normal attachment verification, not automatic send");

                File.Delete(recorder + ".active");
                Click(window, mic);
                WaitFor(() => workspace.IsRecordingVoice && File.Exists(recorder + ".active"), "second local recording started");
                workspace.ActiveThread = second;
                WaitFor(() => !workspace.IsComposerMediaActive, "switching conversations cancels the native recording");
                Require(workspace.ComposerText.Length == 0 && workspace.Attachments.Count == 0 &&
                    !Directory.EnumerateFileSystemEntries(Path.Combine(root.FullName, "private")).Any(),
                    "recording and screenshot output does not leak into a different conversation or remain in the private spool");
            }
            finally { window.Close(); }
        }
        finally { root.Delete(recursive: true); }

        static void WaitFor(Func<bool> condition, string message)
        {
            for (var i = 0; i < 125 && !condition(); i++) Pump(30);
            Require(condition(), message);
        }
    }
}
