using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeEditorThemeImport(bool fromFile)
    {
        const string themeName = "JSONC Night";
        const int canvasRgb = 11062;
        var importedCanvas = Color.FromRgb(0x00, 0x2b, 0x36);
        const string storageKey = "desktop.appearance.imported-editor-themes";
        const string jsonc = """
            {
              // VS Code themes use JSONC even with a .json extension.
              "name": "JSONC Night",
              "colors": {
                "editor.background": "#002b36",
              },
              "tokenColors": [],
            }
            """;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-editor-theme-import-");
        var databasePath = Path.Combine(fixture.FullName, "fresh.sqlite");
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        Color? builtInCanvas = null;
        try
        {
            using (var store = new SqliteOrchestrationEngine(databasePath))
            {
                Require(store.ReadSetting(storageKey) is null, "the fresh desktop settings store has no imported theme");
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                var workspace = CreatePersistentWorkspace(store);
                var settings = new SettingsWindow { DataContext = workspace.Settings, Width = 920, Height = 760 };
                var main = new MainWindow { DataContext = workspace, Width = 1080, Height = 720 };
                Window? modal = null;
                main.Show();
                settings.Show(main);
                settings.Activate();
                try
                {
                    workspace.Settings.OpenPage("Appearance");
                    WaitFor(() => settings.GetVisualDescendants().OfType<Button>().Any(button =>
                        button.IsEffectivelyVisible && button.DataContext is SettingRowViewModel { Name: "主题" }),
                        "native Settings shows its ordinary Appearance theme selector");
                    WaitFor(() => Canvas(main) is not null, "the actual main window displays a typed built-in canvas brush");
                    builtInCanvas = Canvas(main);
                    Console.WriteLine("W1094 native preflight: the actual Appearance settings and built-in theme chooser are mounted in a fresh profile.");
                    Require(AppearanceControl<Button>(settings, "ImportEditorThemeButton") is { IsEffectivelyVisible: true },
                        "W1094 red: native Appearance needs an Import Editor Theme button.");

                    var browseCalls = 0;
                    if (fromFile)
                    {
                        var path = Path.Combine(fixture.FullName, "night.json");
                        File.WriteAllText(path, jsonc, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        var file = settings.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult();
                        Require(file is not null && file.Name == "night.json" && file.TryGetLocalPath() == path,
                            "the offline chooser will return an actual Avalonia local night.json storage item");
                        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> chooser = options =>
                        {
                            browseCalls++;
                            Require(!options.AllowMultiple, "theme file chooser requests one selection at a time");
                            return Task.FromResult<IReadOnlyList<IStorageFile>>([file!]);
                        };
                        var type = typeof(SettingsWindow);
                        if (type.GetField("ImportedThemeFileChooser", hidden) is { } field)
                            field.SetValue(settings, chooser);
                        else
                            type.GetProperty("ImportedThemeFileChooser", hidden)!.SetValue(settings, chooser);
                    }

                    ClickReady(settings, AppearanceControl<Button>(settings, "ImportEditorThemeButton")!);
                    WaitFor(() => settings.OwnedWindows.Count(window => window.IsVisible &&
                        window.GetType().Name == "ImportedThemeImportWindow") == 1,
                        "physical Import opens the actual owned native theme dialog");
                    modal = settings.OwnedWindows.Single(window => window.IsVisible &&
                        window.GetType().Name == "ImportedThemeImportWindow");
                    var input = modal.FindControl<TextBox>("ThemeJsonText")!;
                    var add = modal.FindControl<Button>("AddImportedTheme")!;
                    WaitFor(() => modal.IsActive && input.IsEffectivelyVisible && input.Bounds.Height > 0,
                        "the real dialog is active and Theme JSON has layout");
                    if (fromFile)
                        ClickReady(modal, modal.FindControl<Button>("BrowseThemeJson")!);
                    else
                    {
                        var point = Center(input, modal);
                        modal.MouseMove(point);
                        modal.MouseDown(point, MouseButton.Left);
                        modal.MouseUp(point, MouseButton.Left);
                        WaitFor(() => input.IsFocused, "the actual multiline Theme JSON input owns native paste");
                        modal.Clipboard!.SetTextAsync(jsonc).GetAwaiter().GetResult();
                        var modifier = ClipboardModifier(Key.V);
                        modal.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                        modal.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                    }
                    WaitFor(() => input.Text == jsonc,
                        "the real Theme JSON control contains the exact unmodified JSONC before Add");
                    Require(browseCalls == (fromFile ? 1 : 0) && store.ReadSetting(storageKey) is null,
                        "only the requested input route ran and neither has saved a theme before Add");
                    WaitFor(() => add.IsEffectivelyEnabled, "the valid fixture enables the actual Add button");
                    ClickReady(modal, add);
                    WaitFor(() => !modal.IsVisible && store.ReadSetting(storageKey) is { Length: > 0 },
                        "explicit Add closes the actual dialog and stores the imported catalog");
                    Require(SingleExactTheme(store.ReadSetting(storageKey)!, selected: null) && Canvas(main) == builtInCanvas,
                        "the catalog contains just JSONC Night with the typed canvas, without automatically applying it");
                    WaitFor(() => SelectorContainsTheme(settings), "the saved name is selected in real Appearance");
                    ClickReady(settings, AppearanceControl<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => Canvas(main) == importedCanvas &&
                        SingleExactTheme(store.ReadSetting(storageKey)!, selected: themeName),
                        "actual Apply sets the MainWindow canvas and persists the exact selected name");
                }
                finally
                {
                    if (modal is { IsVisible: true }) modal.Close();
                    settings.Close();
                    main.Close();
                    CloseThemeWorkspace(workspace);
                }
            }

            using var reopenedStore = new SqliteOrchestrationEngine(databasePath);
            Require(SingleExactTheme(reopenedStore.ReadSetting(storageKey)!, selected: themeName),
                "fresh SQLite reader observes exactly the saved and selected imported theme");
            var reopenedWorkspace = CreatePersistentWorkspace(reopenedStore);
            var reopenedSettings = new SettingsWindow
            {
                DataContext = reopenedWorkspace.Settings, Width = 920, Height = 760
            };
            var reopenedMain = new MainWindow { DataContext = reopenedWorkspace, Width = 1080, Height = 720 };
            reopenedMain.Show();
            reopenedSettings.Show(reopenedMain);
            reopenedSettings.Activate();
            try
            {
                reopenedWorkspace.Settings.OpenPage("Appearance");
                WaitFor(() => SelectorContainsTheme(reopenedSettings) && Canvas(reopenedMain) == importedCanvas,
                    "fresh native Appearance and MainWindow restore the exact selected theme from SQLite");
                ClickReady(reopenedSettings, AppearanceControl<Button>(reopenedSettings, "ResetImportedThemeButton")!);
                WaitFor(() => Canvas(reopenedMain) == builtInCanvas &&
                    SingleExactTheme(reopenedStore.ReadSetting(storageKey)!, selected: null),
                    "actual Reset restores the original built-in canvas and preserves only the imported catalog entry");
            }
            finally { reopenedSettings.Close(); reopenedMain.Close(); CloseThemeWorkspace(reopenedWorkspace); }
            Console.WriteLine($"W1094 native editor theme ({(fromFile ? "file" : "paste")}): exact JSONC, one named canvas, fresh persisted Appearance.");
        }
        finally
        {
            app.RequestedThemeVariant = previousVariant;
            fixture.Delete(recursive: true);
        }

        bool SelectorContainsTheme(SettingsWindow settings) =>
            AppearanceControl<ComboBox>(settings, "ImportedThemeSelector") is { IsEffectivelyVisible: true, SelectedItem: { } theme } &&
            theme.GetType().GetProperty("Name")?.GetValue(theme) as string == themeName;

        bool SingleExactTheme(string payload, string? selected)
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("themes", out var themes) || themes.ValueKind != JsonValueKind.Array ||
                themes.GetArrayLength() != 1 || themes[0] is not { ValueKind: JsonValueKind.Object } item ||
                !root.TryGetProperty("selectedName", out var savedSelection)) return false;
            return item.TryGetProperty("name", out var name) && name.GetString() == themeName &&
                item.TryGetProperty("canvasRgb", out var color) && color.TryGetInt32(out var rgb) && rgb == canvasRgb &&
                item.TryGetProperty("isDark", out var dark) && dark.ValueKind == JsonValueKind.True &&
                (selected is null ? savedSelection.ValueKind == JsonValueKind.Null : savedSelection.GetString() == selected);
        }

        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;

        MainWindowViewModel CreatePersistentWorkspace(SqliteOrchestrationEngine store)
        {
            // Static previews intentionally disable PersistentEngine, including
            // appearance writes. Fixtures must exercise the ordinary SQLite path.
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            if (typeof(SettingsViewModel).GetProperty("CanImportEditorThemes") is { } importAvailable)
                Require(importAvailable.GetValue(workspace.Settings) is true,
                    "the theme fixture uses ordinary persistent Settings, not static preview");
            return workspace;
        }

        void CloseThemeWorkspace(MainWindowViewModel workspace) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);

        static T? AppearanceControl<T>(SettingsWindow settings, string name) where T : Control =>
            settings.GetVisualDescendants().OfType<T>().SingleOrDefault(control =>
                control.Name == name && control.IsEffectivelyVisible);

        static void ClickReady(Window window, Button button)
        {
            window.Activate();
            WaitFor(() => window.IsVisible && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0 && ReferenceEquals(TopLevel.GetTopLevel(button), window),
                $"theme control {button.Name} is a mounted enabled {window.GetType().Name} button");
            button.BringIntoView();
            Point? target = null;
            string lastHits = "";
            try
            {
                WaitFor(() =>
                {
                    var hits = new List<string>();
                    foreach (var y in new[] { 0.5, 0.25, 0.75 })
                    foreach (var x in new[] { 0.5, 0.25, 0.75 })
                    {
                        var place = button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window);
                        if (place is not { } point || point.X < 0 || point.Y < 0 ||
                            point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height)
                            continue;
                        var hit = window.InputHitTest(point);
                        hits.Add($"{point}={hit?.GetType().Name}:{(hit as Control)?.Name}");
                        if (hit is Visual visual && (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                        {
                            target = point;
                            return true;
                        }
                    }
                    lastHits = string.Join(", ", hits);
                    return false;
                }, $"the actual native theme button {button.Name} owns an interior pointer target");
            }
            catch (InvalidOperationException)
            {
                var scroll = button.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
                Console.WriteLine($"W1094 pointer diagnostic {button.Name}: active={window.IsActive}; enabled={button.IsEffectivelyEnabled}; " +
                    $"button={button.Bounds}; client={window.ClientSize}; scroll={scroll?.Offset}/{scroll?.Viewport}; hits={lastHits}");
                throw;
            }
            window.MouseMove(target!.Value);
            window.MouseDown(target.Value, MouseButton.Left);
            window.MouseUp(target.Value, MouseButton.Left);
            Pump(110);
        }
    }
}
