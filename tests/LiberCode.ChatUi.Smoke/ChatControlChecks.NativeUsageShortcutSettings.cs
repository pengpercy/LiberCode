using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeUsageShortcutSettings()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string usage = "keybindings:usage.open";
        const string palette = "keybindings:commandPalette.toggle";
        const string alternate = "keybindings:composer.sendAlternate";
        var root = Directory.CreateTempSubdirectory("lc-native-usage-binding-settings-");
        try
        {
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(palette, "mod+k");
            store.WriteSetting(alternate, "alt+q");
            Require(fresh.ReadSetting(usage) is null, "fresh real local settings have no Usage key");
            Visit((settings, enable, _) =>
            {
                Require(RowShows(enable, "off"), "the actual settings row displays off when Usage binding is absent");
                Press(settings, enable);
                WaitFor(() => fresh.ReadSetting(usage) == "mod+e" && RowShows(enable, "mod+e"),
                    "physical Mod+E settings button updates the actual row and its durable setting");
                Unrelated();
            });
            Visit((settings, enable, disable) =>
            {
                Require(RowShows(enable, "mod+e") && fresh.ReadSetting(usage) == "mod+e",
                    "new workspace and real settings window read the persisted opt-in");
                Press(settings, disable);
                WaitFor(() => fresh.ReadSetting(usage) == "off" && RowShows(enable, "off"),
                    "physical Restore default button disables Usage only and renders off");
                Unrelated();
            });
            Visit((_, enable, _) => Require(RowShows(enable, "off") && fresh.ReadSetting(usage) == "off",
                "a second remount keeps the explicit disabled choice"));
            Unrelated();
            Console.WriteLine("W1105 native Usage binding settings: actual off, Mod+E, reopen, restore default and unrelated key preservation.");

            void Visit(Action<SettingsWindow, Button, Button> run)
            {
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 875, DataContext = vm };
                window.Show();
                try
                {
                    vm.Settings.OpenPage("Keybindings");
                    vm.IsSettingsOpen = true;
                    SettingsWindow? settings = null;
                    WaitFor(() => (settings = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault(child => child.IsVisible))
                        is not null && vm.Settings.SelectedPage?.Name == "Keybindings", "normal Keybindings settings window is real and owned");
                    Button? enable = null;
                    Button? disable = null;
                    WaitFor(() =>
                    {
                        enable = settings!.GetVisualDescendants().OfType<Button>()
                            .SingleOrDefault(button => button.Name == "EnableUsageOpenShortcut" && button.IsEffectivelyVisible);
                        disable = settings.GetVisualDescendants().OfType<Button>()
                            .SingleOrDefault(button => button.Name == "DisableUsageOpenShortcut" && button.IsEffectivelyVisible);
                        return enable is not null && disable is not null;
                    }, "actual Keybindings mounts both Usage controls");
                    run(settings!, enable!, disable!);
                }
                finally
                {
                    foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }

            void Unrelated() => Require(fresh.ReadSetting(palette) == "mod+k" && fresh.ReadSetting(alternate) == "alt+q",
                "persisting or resetting Usage does not change either independent command binding");

            static bool RowShows(Button button, string value) => button.GetVisualParent() is StackPanel row &&
                row.Children.OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == value);

            void Press(SettingsWindow settings, Button button)
            {
                button.BringIntoView();
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    settings.InputHitTest(Center(button, settings)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                    "native scroll has realized the exact Settings option under the pointer");
                Click(settings, button);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
