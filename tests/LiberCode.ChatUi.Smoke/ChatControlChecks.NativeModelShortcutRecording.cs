using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeModelShortcutRecording()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-picker-recorder-");
        var uiText = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var preference = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = uiText.GetMethod("SetLanguage")!;
        var originalLanguage = (string)preference.GetValue(null)!;
        try
        {
            var file = Path.Combine(fixture.FullName, "settings.db");
            using var store = new SqliteOrchestrationEngine(file);
            store.WriteSetting("language", "English");
            var setting = "keybindings:" + ModelPickerShortcuts.Toggle;
            store.WriteSetting(setting, "mod+shift+m");
            var vm = new MainWindowViewModel(store);
            setLanguage.Invoke(null, ["English"]);
            vm.Settings.OpenPage("Keybindings");
            var window = new SettingsWindow { DataContext = vm.Settings, Width = 1050, Height = 900 };
            window.Show();
            try
            {
                Pump(160);
                var text = window.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => box.IsEffectivelyVisible && box.DataContext is SettingRowViewModel candidateRow && candidateRow.Value == "mod+shift+m");
                var row = (SettingRowViewModel)text.DataContext!;
                var recorder = window.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Name == "RecordPickerShortcut" && ReferenceEquals(button.DataContext, row));
                Require(recorder is not null, "the visible Keybindings row has a native shortcut recorder");
                var record = recorder!;
                record.BringIntoView();
                Pump(70);
                var idle = record.Content;
                Require(Equals(idle, "Record") && AutomationProperties.GetName(record) == "Record shortcut" &&
                    AutomationProperties.GetHelpText(record) == "Press a key combination, or Escape to cancel.",
                    "the recorder button and its help use the selected English label catalog");
                Click(window, record);
                Require(record.IsFocused && Equals(record.Content, "Press a shortcut"), "clicking the real recorder arms this row");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Press(OperatingSystem.IsMacOS() ? Key.LWin : Key.LeftCtrl, mod);
                Press(Key.LeftShift, mod | RawInputModifiers.Shift);
                Require(record.IsFocused && !Equals(idle, record.Content) && row.Value == "mod+shift+m" &&
                    store.ReadSetting(setting) == "mod+shift+m", "modifier-only input waits without replacing the stored binding");
                Press(Key.K, mod | RawInputModifiers.Shift, PhysicalKey.K, "K");
                Require(Equals(idle, record.Content) && row.Value == "mod+shift+k" &&
                    store.ReadSetting(setting) == "mod+shift+k", "the next complete chord persists in canonical platform mod syntax");
                Click(window, record);
                Press(Key.Escape);
                Press(Key.J, mod | RawInputModifiers.Shift, PhysicalKey.J, "J");
                Require(Equals(idle, record.Content) && row.Value == "mod+shift+k" &&
                    store.ReadSetting(setting) == "mod+shift+k", "Escape cancels capture and leaves later key events unrecorded");
                Click(window, record);
                text.Focus();
                Pump(70);
                Require(Equals(idle, record.Content), "leaving the recording control cancels without saving");
            }
            finally { window.Close(); }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            Require(reopened.ReadSetting(setting) == "mod+shift+k", "the new shortcut survives reopening SQLite");
            Console.WriteLine("Native picker shortcut recording waits on modifiers, saves one full chord, and cancels cleanly.");

            void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None, PhysicalKey physical = default, string? symbol = null)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(65);
            }
        }
        finally
        {
            setLanguage.Invoke(null, [originalLanguage]);
            fixture.Delete(recursive: true);
        }
    }
}
