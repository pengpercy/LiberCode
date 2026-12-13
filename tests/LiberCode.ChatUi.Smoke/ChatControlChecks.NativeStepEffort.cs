using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen composerProviderState.test.tsx:165; Claude exposes both native
    // context-window and effort controls, unlike the synthetic web model.
    internal static void NativeStepEffort()
    {
        const string prompt = "Fix the bug";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var driver = ProviderDriverKind.Claude;
        var selection = new ModelSelection("offline-levels", driver, "fixture", "low", ContextWindow: "1m");
        ProviderInstanceInfo[] catalog =
        [
            new(selection.InstanceId, driver, "Offline", "", true, true,
                [new(selection.ModelId, "Fixture", driver, ["low", "medium", "high"], "medium",
                     ContextWindows: ["200k", "1m"], DefaultContextWindow: "200k"),
                 new("plain", "Plain", driver, [], "")])
        ];
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("effort", "Local", "Fixture", selection);
        var history = engine.AppendTurn(thread.ThreadId, "Existing prompt", "Already answered", selection);
        thread = engine.GetThread(thread.ThreadId)!;
        var other = engine.CreateThread("effort", "Local", "Other", selection);
        var plain = engine.CreateThread("effort", "Local", "Plain", new(selection.InstanceId, driver, "plain", ""));
        var vm = new MainWindowViewModel(engine, staticPreview: true);
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, catalog);
        vm.ActiveThread = null;
        vm.ActiveThread = thread;
        var main = new MainWindow { Width = 1190, Height = 780, DataContext = vm };
        var field = typeof(MainWindow).GetField("_commandPalette", hidden)!;
        main.Show();
        try
        {
            Pump(180);
            var editor = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Require(editor.IsEffectivelyVisible && editor.Focus(), "the normal draft can receive text");
            main.KeyTextInput(prompt);
            Pump(120);
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
            Require(editor.Text == prompt && vm.ComposerText == prompt && editor.CaretIndex == 0 &&
                vm.PickerEfforts.Select(level => level.Value).SequenceEqual(["low", "medium", "high"]) &&
                vm.PickerContextWindows.Single(option => option.IsSelected).Value == "1m",
                "the live draft starts on a three-level catalog with non-default context");
            Step(false, "low", "high");
            Step(true, "high", "low");
            Step(true, "low", "medium");
            Step(true, "medium", "high");
            Step(false, "high", "medium");

            var old = Open(false);
            var saved = engine.GetThread(thread.ThreadId)!;
            vm.ActiveThread = other;
            PressEnter(old);
            Require(old.IsVisible && vm.SelectedEffort == "low" && engine.GetThread(thread.ThreadId) == saved &&
                engine.GetThread(other.ThreadId) == other, "a stale command cannot change either conversation");
            old.Close();
            Pump(100);
            vm.ActiveThread = plain;
            Pump(100);
            Require(vm.PickerEfforts.Count == 0 && editor.Focus(), "a fixed model offers no reasoning options");
            var blocked = Open(true, available: false);
            blocked.Close();
            Require(engine.GetThread(plain.ThreadId) == plain && engine.GetThread(thread.ThreadId) == saved,
                "opening the palette for a fixed model never changes it or posts a message");

            void Step(bool next, string before, string after)
            {
                Require(vm.SelectedEffort == before && editor.IsFocused, "the draft owns focus before opening the palette");
                var palette = Open(next);
                PressEnter(palette);
                Require(!palette.IsVisible && editor.IsFocused && vm.SelectedEffort == after &&
                    vm.PickerEfforts.Single(level => level.IsSelected).Value == after,
                    $"the confirmed palette action steps {before} to {after} and returns editor focus");
                var updated = engine.GetThread(thread.ThreadId)!;
                Require(updated.Selection == (selection with { Effort = after }) && updated.Turns.Single() == history &&
                    editor.Text == prompt && vm.ComposerText == prompt && editor.CaretIndex == 0 &&
                    editor.SelectionStart == 0 && editor.SelectionEnd == 0,
                    "only the reasoning level changes; the context, draft and cursor survive");
            }

            Window Open(bool next, bool available = true)
            {
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Pump(180);
                var palette = (Window)field.GetValue(main)!;
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults");
                Require(palette.IsVisible && input.IsFocused, "the main shortcut opens the real search field");
                var query = next ? ">increase effort" : ">decrease effort";
                palette.KeyTextInput(query);
                Pump(110);
                Require(input.Text == query && input.IsFocused, "the palette received the complete reasoning action search");
                Require(available ? results.ItemCount == 1 && results.SelectedIndex == 0 : results.ItemCount == 0,
                    $"reasoning command result: query={query}, available={available}, matches={results.ItemCount}");
                return palette;
            }
        }
        finally
        {
            if (field.GetValue(main) is Window { IsVisible: true } palette) palette.Close();
            main.Close();
        }

        static void PressEnter(Window palette)
        {
            palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            if (palette.IsVisible) palette.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(160);
        }
    }
}
