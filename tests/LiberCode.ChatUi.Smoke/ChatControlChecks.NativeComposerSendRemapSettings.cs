using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerSendRemapSettings()
    {
        const string alternate = "keybindings:composer.sendAlternate";
        const string background = "keybindings:composer.sendBackground";
        var temp = Directory.CreateTempSubdirectory("lc-remap-settings-");
        var path = Path.Combine(temp.FullName, "device.db");
        try
        {
            using (var db = new SqliteOrchestrationEngine(path))
                Visit(db, (window, button) =>
                {
                    Record(window, button("RecordComposerAlternateShortcut"), Key.Q, PhysicalKey.Q);
                    Record(window, button("RecordComposerBackgroundShortcut"), Key.B, PhysicalKey.B);
                    Require(db.ReadSetting(alternate) == "alt+q" && db.ReadSetting(background) == "alt+b",
                        "both native recorder actions persist their gesture");
                });
            using (var db = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                Visit(db, (window, button) =>
                {
                    Require(Row(button("RecordComposerAlternateShortcut")).Value == "Alt+Q" &&
                            Row(button("RecordComposerBackgroundShortcut")).Value == "Alt+B",
                        "reopened settings display both saved bindings");
                    Click(window, button("ResetComposerAlternateShortcut"));
                    Require(db.ReadSetting(alternate) == "" && db.ReadSetting(background) == "alt+b",
                        "reset changes only its own binding");
                });
            using (var db = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                Visit(db, (_, button) =>
                {
                    Require(db.ReadSetting(alternate) == "" && db.ReadSetting(background) == "alt+b" &&
                            Row(button("RecordComposerAlternateShortcut")).Value is ("默认" or "Default") &&
                            Row(button("RecordComposerBackgroundShortcut")).Value == "Alt+B",
                        "reopened settings preserve the independent reset");
                });
            Console.WriteLine("Native composer remap settings: capture, persist, reopen, and reset.");
        }
        finally { temp.Delete(recursive: true); }

        static SettingRowViewModel Row(Button button) => (SettingRowViewModel)button.DataContext!;

        static void Visit(SqliteOrchestrationEngine db, Action<SettingsWindow, Func<string, Button>> action)
        {
            var vm = new MainWindowViewModel(db);
            vm.Settings.OpenPage("Keybindings");
            var window = new SettingsWindow { Width = 1050, Height = 900, DataContext = vm.Settings };
            window.Show();
            try
            {
                Pump(220);
                action(window, name =>
                {
                    var button = window.GetVisualDescendants().OfType<Button>()
                        .Single(x => x.Name == name && x.IsEffectivelyVisible);
                    button.BringIntoView();
                    Pump(110);
                    return button;
                });
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            }
        }

        static void Record(SettingsWindow window, Button button, Key key, PhysicalKey physicalKey)
        {
            Click(window, button);
            Require(button.IsFocused, "native settings recorder owns the key event");
            window.KeyPress(key, RawInputModifiers.Alt, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.Alt, physicalKey, null);
            Pump(130);
        }
    }
}
