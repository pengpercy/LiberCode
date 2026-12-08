using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeThemeValueIsNotCss()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-native-theme-");
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        try
        {
            using var database = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "theme.db"));
            const string invalidSaved = "@import \"x.css\";";
            database.WriteSetting("theme", invalidSaved);
            var workspace = new MainWindowViewModel(database);
            var window = new MainWindow { DataContext = workspace, Width = 1100, Height = 730 };
            var settings = new SettingsWindow { DataContext = workspace.Settings, Width = 880, Height = 650 };
            window.Show();
            settings.Show();
            try
            {
                app.RequestedThemeVariant = ThemeVariant.Default;
                workspace.Settings.OpenPage("Appearance");
                Pump(180);
                var trigger = settings.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.DataContext is SettingRowViewModel { Name: "主题" });
                var row = (SettingRowViewModel)trigger.DataContext!;
                var menu = (MenuFlyout)trigger.Flyout!;
                Require(row.Value == "跟随系统" && workspace.Settings.DeviceTheme == "跟随系统" &&
                    app.RequestedThemeVariant == ThemeVariant.Default && database.ReadSetting("theme") == invalidSaved,
                    "an invalid stored appearance value is ignored and not silently rewritten");
                Require(menu.ItemsSource!.Cast<SettingsMenuOption>().Select(option => option.Value)
                    .SequenceEqual(["跟随系统", "浅色", "深色"]), "native theme menu has only its three concrete options");
                var dark = menu.ItemsSource!.Cast<SettingsMenuOption>().Single(option => option.Value == "深色");
                dark.Owner!.ChooseOptionCommand.Execute(dark.Value);
                Pump(100);
                Require(row.Value == "深色" && database.ReadSetting("theme") == "深色" &&
                    app.RequestedThemeVariant == ThemeVariant.Dark && window.ActualThemeVariant == ThemeVariant.Dark,
                    "the native settings menu retains Dark in SQLite and updates the actual window palette");
                Require(window.TryGetResource("PrimaryTextBrush", ThemeVariant.Dark, out var before) &&
                    before is ISolidColorBrush, "built-in palette supplies typed brushes");

                var invalid = new[]
                {
                    "url(\"https://example.invalid/a\")", "\"@import\"", "url(\"/api/thing\")",
                    "u\\72l(https://example.invalid/never)", "url(\"data:image/png;base64,AA\")",
                    "a { mask: var(--none, url(https://example.invalid/k)); color: red }", "#ffffff"
                };
                foreach (var payload in invalid)
                {
                    row.ChooseOptionCommand.Execute(payload);
                    row.Value = payload; // Covers the same value setter used by the SQLite restore.
                }
                Pump(100);
                Require(row.Value == "深色" && database.ReadSetting("theme") == "深色" &&
                    window.ActualThemeVariant == ThemeVariant.Dark, "CSS-like and arbitrary color input cannot select a native theme");
                Require(window.TryGetResource("PrimaryTextBrush", ThemeVariant.Dark, out var after) &&
                    after is ISolidColorBrush restored && restored.Color == ((ISolidColorBrush)before!).Color,
                    "rejecting input leaves the actual typed palette unchanged");

                var light = menu.ItemsSource!.Cast<SettingsMenuOption>().Single(option => option.Value == "浅色");
                light.Owner!.ChooseOptionCommand.Execute(light.Value);
                Pump(100);
                Require(window.ActualThemeVariant == ThemeVariant.Light && database.ReadSetting("theme") == "浅色",
                    "the exact validated Light choice still updates the window and persists");
                var reopened = new MainWindowViewModel(database);
                try { Require(reopened.Settings.DeviceTheme == "浅色", "startup restores a valid native theme choice"); }
                finally { Close(reopened); }
            }
            finally
            {
                settings.Close();
                window.Close();
                Close(workspace);
            }
        }
        finally
        {
            app.RequestedThemeVariant = previous;
            directory.Delete(recursive: true);
        }
        Console.WriteLine("Native theme values: exact fixed options, invalid restored value ignored, visual palette and persistence unchanged by CSS.");
    }

    private static void Close(MainWindowViewModel workspace) => typeof(MainWindowViewModel)
        .GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, null);
}
