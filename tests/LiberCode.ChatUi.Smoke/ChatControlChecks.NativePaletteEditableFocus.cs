using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteEditableFocus()
    {
        // T3 keybindingsFocus.test.ts:40, exact frozen case a9826242eee25386.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string setting = "keybindings:commandPalette.toggle";
        var fixture = Directory.CreateTempSubdirectory("palette-focus-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "settings.db"));
            store.WriteSetting(setting, "mod+shift+j");
            var thread = store.CreateThread("palette-focus", "Palette Focus", "Editable focus", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var main = new MainWindow { DataContext = vm, Width = 1200, Height = 850 };
            var paletteField = typeof(MainWindow).GetField("_commandPalette", hidden)!;
            var settingsField = typeof(MainWindow).GetField("_settingsWindow", hidden)!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            main.Show();
            try
            {
                Pump(160);
                var editor = main.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "MessageInput");
                var outside = main.GetVisualDescendants().OfType<Button>().Single(x => x.Name == "SidebarPullRequestsButton");
                Require(outside.Focus() && outside.IsFocused, "the real sidebar button accepts noneditable focus");
                vm.Settings.OpenPage("Keybindings");
                vm.IsSettingsOpen = true;
                Pump(160);
                var settings = settingsField.GetValue(main) as Window ?? throw new InvalidOperationException("Settings did not open");
                var recorder = settings.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && (button.Name is "RecordPickerShortcut" or "RecordPaletteShortcut")
                    && button.DataContext is SettingRowViewModel row && row.Value == "mod+shift+j");
                Require(recorder is not null, "the command palette has a visible native shortcut recorder");
                recorder!.BringIntoView();
                Pump(70);
                Click(settings, recorder!);
                settings.KeyPress(Key.K, mod, PhysicalKey.K, "K");
                settings.KeyRelease(Key.K, mod, PhysicalKey.K, "K");
                Pump(70);
                Require(store.ReadSetting(setting) == "mod+k", "recording the complete native chord persists Mod+K");

                settings.Close();
                var inputBarrier = false;
                Dispatcher.UIThread.Post(() => inputBarrier = true, DispatcherPriority.Input);
                for (var i = 0; i < 30 && !inputBarrier; i++) Pump(20);
                Require(inputBarrier, "Settings' deferred input-priority focus restoration finished before testing");
                Require(editor.Focus() && editor.IsFocused, "the real composer is the editable focus target");
                main.KeyPress(Key.K, mod, PhysicalKey.K, "K");
                main.KeyRelease(Key.K, mod, PhysicalKey.K, "K");
                Pump(100);
                Require(paletteField.GetValue(main) is not Window { IsVisible: true } && editor.IsFocused,
                    "the recorded Mod+K neither opens the palette nor changes editable focus");

                Require(outside.Focus() && outside.IsFocused, "the same chord now has a noneditable target");
                main.KeyPress(Key.K, mod, PhysicalKey.K, "K");
                main.KeyRelease(Key.K, mod, PhysicalKey.K, "K");
                Pump(100);
                Require(paletteField.GetValue(main) is Window { IsVisible: true },
                    "the recorded Mod+K opens the real palette outside editable focus");
                Console.WriteLine("Native command palette recorder and editable focus routing passed.");
            }
            finally
            {
                if (paletteField.GetValue(main) is Window { IsVisible: true } palette) palette.Close();
                main.Close();
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
