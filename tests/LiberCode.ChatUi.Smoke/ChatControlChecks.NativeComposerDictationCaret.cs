using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // ComposerPromptEditorTiptap.input.browser.test.tsx:738. Exercise native focus,
    // not recording: the button drives real session boundaries but no capture device.
    internal static void NativeComposerDictationCaret()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("dictation", "Fixture", "First", Selection);
        var second = engine.CreateThread("dictation", "Fixture", "Second", Selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = first };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var begin = typeof(MainWindowViewModel).GetMethod("BeginComposerMedia", hidden)!;
        var finish = typeof(MainWindowViewModel).GetMethod("FinishComposerMedia", hidden)!;
        object? active = null;
        var clicks = 0;
        var voice = new AsyncRelayCommand(() =>
        {
            clicks++;
            if (active is null)
                active = begin.Invoke(vm, [true, false]) ?? throw new InvalidOperationException("No voice session");
            else
                vm.IsRecordingVoice = false; // Recording stopped, recognition still outstanding.
            return Task.CompletedTask;
        });
        var original = vm.ToggleVoiceCommand;
        typeof(MainWindowViewModel).GetFields(hidden)
            .Single(field => ReferenceEquals(field.GetValue(vm), original)).SetValue(vm, voice);
        Require(ReferenceEquals(vm.ToggleVoiceCommand, voice), "the microphone is inert before binding");
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 960, Height = 620, Content = composer };
        try
        {
            window.Show();
            window.Activate();
            Pump(170);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var mic = composer.FindControl<Button>("ComposerVoiceButton")!;
            var other = composer.FindControl<Button>("ModelPickerButton")!;
            Require(ReferenceEquals(mic.Command, voice), "only the injected local lifecycle receives microphone clicks");

            Start();
            Click(window, mic);
            Require(clicks == 2 && vm.IsComposerMediaActive && !vm.IsRecordingVoice && mic.IsFocused,
                "ending recording alone must not return the caret during transcription");
            Complete();
            var restored = editor.IsFocused && editor.CaretIndex == 2 && editor.SelectionStart == 2 &&
                editor.SelectionEnd == 2 && editor.Text == "Draft";
            window.KeyTextInput("X");
            Pump(80);
            Require(restored && editor.Text == "DrXaft" && vm.ComposerText == "DrXaft" && editor.CaretIndex == 3,
                $"dictation must resume at Dr|aft before typing X: restored={restored}, focused={editor.IsFocused}, caret={editor.CaretIndex}, text={editor.Text}");

            Start();
            Require(other.Focus(), "the user moves to another toolbar control");
            Complete();
            Require(other.IsFocused && vm.ComposerText == "Draft", "a new keyboard owner keeps focus");

            Start();
            Require(editor.Focus(), "the user deliberately returns to edit before completion");
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 4;
            Complete();
            window.KeyTextInput("Y");
            Pump(65);
            Require(vm.ComposerText == "DrafYt", "the user's later caret wins");

            Start();
            vm.ComposerText = ComposerTranscriptSpacing.Append(vm.ComposerText, "spoken");
            Complete();
            Require(mic.IsFocused && editor.Text == "Draft spoken", "an appended transcript supersedes the old caret");

            Start();
            vm.ComposerText = "replaced";
            vm.ComposerText = "Draft";
            Complete();
            Require(mic.IsFocused, "replacing the text then reverting it cannot revive the old focus request");

            Start();
            vm.ActiveThread = second;
            vm.ActiveThread = first;
            Pump(110);
            Complete();
            Require(mic.IsFocused && editor.Text == "Draft", "the same draft on another visit is not the original owner");

            Start();
            window.Hide();
            Pump(90);
            Require(!window.IsVisible, "the owner is hidden while the session is outstanding");
            Complete();
            Require(!window.IsVisible && !editor.IsFocused && engine.ListThreads().All(t => t.Turns.Count == 0),
                "a hidden owner gets no focus request, turn or send");

            void Start()
            {
                vm.ComposerText = "Draft";
                Pump(70);
                Require(window.IsActive && editor.Focus() && editor.Text == "Draft" && !vm.IsComposerMediaActive,
                    "the original draft starts focused outside any media operation");
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 2;
                var hit = window.InputHitTest(Center(mic, window)) as Visual;
                Require(mic.IsEffectivelyEnabled && hit is not null && (hit == mic || mic.IsVisualAncestorOf(hit)),
                    "the real microphone button owns the pointer hit");
                var before = clicks;
                Click(window, mic);
                Require(clicks == before + 1 && vm.IsRecordingVoice && vm.IsComposerMediaActive &&
                    active is not null && mic.IsFocused && !editor.IsFocused, "the microphone owns focus during recording");
            }

            void Complete()
            {
                finish.Invoke(vm, [active ?? throw new InvalidOperationException("Missing session")]);
                active = null;
                Pump(90);
                Require(!vm.IsComposerMediaActive && !vm.IsRecordingVoice, "the real media lifecycle completed");
            }
        }
        finally
        {
            if (active is not null) finish.Invoke(vm, [active]);
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
