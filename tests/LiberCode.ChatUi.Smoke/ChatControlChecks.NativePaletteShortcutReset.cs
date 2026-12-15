using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteShortcutReset()
    {
        const string setting = "keybindings:commandPalette.toggle";
        var root = Directory.CreateTempSubdirectory("palette-reset-");
        try
        {
            var path = Path.Combine(root.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(setting, "mod+k");
            var workspace = new MainWindowViewModel(store);
            var main = new MainWindow { Width = 1200, Height = 850, DataContext = workspace };
            main.Show();
            try
            {
                Pump(160);
                var native = NativeMenu.GetMenu(main) ?? throw new InvalidOperationException("Missing main-window native menu");
                var items = native.Items.OfType<NativeMenuItem>()
                    .SelectMany(item => item.Menu?.Items.OfType<NativeMenuItem>() ?? []).ToArray();
                var palette = items.Single(item => item.Header == "命令面板");
                var search = items.Single(item => item.Header == "搜索会话");
                Require(palette.Gesture is null && search.Gesture is null,
                    "configured Mod+K suppresses both competing native menu accelerators");
                workspace.Settings.OpenPage("Keybindings");
                workspace.IsSettingsOpen = true;
                Pump(160);
                var settings = (Window)typeof(MainWindow).GetField("_settingsWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(main)!;
                try
                {
                    var reset = settings.GetVisualDescendants().OfType<Button>()
                        .Single(x => x.IsEffectivelyVisible && x.Name == "ResetPaletteShortcut");
                    reset.BringIntoView();
                    Pump(70);
                    Click(settings, reset);
                    Pump(100);
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                    Require(reopened.ReadSetting(setting) == "mod+shift+p",
                        "real reset button persists the default command palette chord");
                    Require(palette.Gesture is { Key: Key.P } paletteGesture && paletteGesture.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Shift) &&
                            search.Gesture is { Key: Key.K, KeyModifiers: KeyModifiers.Meta },
                        "reset restores the native palette and search accelerators on the existing window");
                }
                finally { settings.Close(); }
            }
            finally { main.Close(); }
        }
        finally { root.Delete(recursive: true); }
    }
}
