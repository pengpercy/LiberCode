using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen vscodeThemeImport.test.ts:73 (native v1 strict JSON) and the
    // existing editor-canvas-only projection, not a full native theme importer.
    internal static void NativeT3ThemeCanvasStrict()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "desktop.appearance.imported-editor-themes";
        const string nativeName = "Native theme", vsName = "Test", lightName = "Native light";
        const string native = """{"version":1,"name":"Native theme","appearance":"dark","colors":{"canvas":"#002b36"}}""";
        const string legacy = "{ // line comment\n \"name\": \"Test\", \"colors\": { \"editor.background\": \"#002b36\" } }";
        const string light = """{"version":1,"name":"Native light","appearance":"light","colors":{"canvas":"#ffffff"}}""";
        var rejected = new[]
        {
            "{ /* native theme */" + native[1..],
            native[..^1] + ",}",
            native.Replace("Native theme", "Wrong version", StringComparison.Ordinal).Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal),
            native.Replace("Native theme", "Wrong mode", StringComparison.Ordinal).Replace("\"dark\"", "\"light\"", StringComparison.Ordinal),
            native.Replace("Native theme", "Duplicate", StringComparison.Ordinal).Replace("\"version\":1", "\"version\":1,\"version\":1", StringComparison.Ordinal),
            native.Replace("Native theme", "Extra role", StringComparison.Ordinal).Replace("\"canvas\":\"#002b36\"", "\"canvas\":\"#002b36\",\"accent\":\"#f08a2c\"", StringComparison.Ordinal),
            native.Replace("Native theme", "Unknown", StringComparison.Ordinal).Replace("\"version\":1", "\"version\":1,\"include\":\"fixture-never-read.json\"", StringComparison.Ordinal),
            native.Replace("Native theme", "Invalid color", StringComparison.Ordinal).Replace("#002b36", "#abcd", StringComparison.Ordinal),
            native.Replace("Native theme", new string('n', 49), StringComparison.Ordinal),
            native.Replace("Native theme", "Mixed VS Code", StringComparison.Ordinal).Replace("\"version\":1", "\"version\":1,\"type\":\"dark\"", StringComparison.Ordinal),
            native.Replace("Native theme", "Duplicate canvas", StringComparison.Ordinal).Replace("\"canvas\":\"#002b36\"", "\"canvas\":\"#002b36\",\"canvas\":\"#002b36\"", StringComparison.Ordinal)
        };
        using var fixture = new TempInspectorFindDirectory();
        var databasePath = Path.Combine(fixture.Root.FullName, "desktop.sqlite");
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        Color? baseCanvas = null;
        ThemeVariant? global = null;
        try
        {
            using (var store = new SqliteOrchestrationEngine(databasePath))
            using (var reader = SqliteOrchestrationEngine.OpenCurrentSchema(databasePath))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                Require(reader.ReadSetting(key) is null, "fresh desktop imported catalog is empty");
                var vm = Persistent(store);
                var settings = new SettingsWindow { DataContext = vm.Settings, Width = 920, Height = 760 };
                var main = new MainWindow { DataContext = vm, Width = 1080, Height = 720 };
                Window? modal = null;
                try
                {
                    main.Show(); settings.Show(main); settings.Activate();
                    Appearance(vm, settings);
                    baseCanvas = Canvas(main);
                    global = app.RequestedThemeVariant;
                    var settingsVariant = settings.ActualThemeVariant;
                    var settingsColor = (settings.Background as ISolidColorBrush)?.Color;
                    var builtInPreference = store.ReadSetting("theme");
                    Require(baseCanvas is not null && global is not null && vm.Settings.CanImportEditorThemes &&
                        vm.Providers.Count == 0 && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
                        "actual persisted settings and local-only theme modal available");
                    modal = OpenImport(settings);
                    Paste(modal, legacy);
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    WaitFor(() => !modal.IsVisible && Chosen(settings, vsName) &&
                        Saved(reader, null, [(vsName, 0x002b36, true)]) && Canvas(main) == baseCanvas,
                        "existing exact frozen VS Code JSONC remains importable without automatically applying");
                    var before = reader.ReadSetting(key);
                    modal = OpenImport(settings);
                    Paste(modal, native);
                    Require(Input(modal).Text == native && reader.ReadSetting(key) == before && Canvas(main) == baseCanvas && GlobalIntact(),
                        "actual native T3 v1 strict JSON entered into owned importer, before any commit");
                    Console.WriteLine("native T3 strict canvas preflight: actual owned importer with exact native v1 JSON, existing VS Code JSONC succeeded, catalog and canvas unchanged");
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    var status = modal.FindControl<TextBlock>("ThemeImportStatus")!;
                    WaitFor(() => !modal.IsVisible || status.Text is { Length: > 0 }, "actual Add accepts native theme or reports exact refusal");
                    if (modal.IsVisible && status.IsEffectivelyVisible && status.Text is ("主题无效或包含不支持的字段。" or "The theme is invalid or has unsupported fields.") &&
                        Input(modal).Text == native && reader.ReadSetting(key) == before && Canvas(main) == baseCanvas && GlobalIntact())
                        Console.WriteLine("native T3 strict canvas old outcome: exact valid v1 native JSON is rejected by existing importer without any state change");
                    Require(!modal.IsVisible, "native T3 strict canvas red: exact strict native v1 canvas format must import");
                    WaitFor(() => Chosen(settings, nativeName) && Saved(reader, null, [(vsName, 0x002b36, true), (nativeName, 0x002b36, true)]) &&
                        Canvas(main) == baseCanvas && GlobalIntact(), "only exact native theme appended; canvas not auto-applied");
                    ClickReady(settings, AppearanceControl<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => ExactCanvas(main, ThemeVariant.Dark, 0x002b36) &&
                        Saved(reader, nativeName, [(vsName, 0x002b36, true), (nativeName, 0x002b36, true)]) && GlobalIntact(),
                        "actual Apply chooses exact native dark canvas locally and persists selection");
                    var unchanged = reader.ReadSetting(key);
                    foreach (var invalid in rejected)
                    {
                        modal = OpenImport(settings);
                        Paste(modal, invalid);
                        ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                        status = modal.FindControl<TextBlock>("ThemeImportStatus")!;
                        WaitFor(() => modal.IsVisible && status.IsEffectivelyVisible &&
                            status.Text is ("主题无效或包含不支持的字段。" or "The theme is invalid or has unsupported fields."),
                            "actual strict importer refuses unsupported native JSON rather than falling through JSONC");
                        Require(Input(modal).Text == invalid && reader.ReadSetting(key) == unchanged &&
                            ExactCanvas(main, ThemeVariant.Dark, 0x002b36) && GlobalIntact(),
                            "strict refusal preserves exact input, catalog, selection and applied canvas");
                        modal.Close();
                    }
                    modal = OpenImport(settings);
                    Paste(modal, light);
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    WaitFor(() => !modal.IsVisible && Chosen(settings, lightName) &&
                        Saved(reader, nativeName, [(vsName, 0x002b36, true), (nativeName, 0x002b36, true), (lightName, 0xffffff, false)]) &&
                        ExactCanvas(main, ThemeVariant.Dark, 0x002b36), "native light format uses matching existing derived appearance, without auto-apply");
                    ClickReady(settings, AppearanceControl<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => ExactCanvas(main, ThemeVariant.Light, 0xffffff) &&
                        Saved(reader, lightName, [(vsName, 0x002b36, true), (nativeName, 0x002b36, true), (lightName, 0xffffff, false)]) &&
                        GlobalIntact(), "actual Apply persists exact local light canvas without global theme change");

                    bool GlobalIntact() => app.RequestedThemeVariant == global && settings.ActualThemeVariant == settingsVariant &&
                        (settings.Background as ISolidColorBrush)?.Color == settingsColor &&
                        store.ReadSetting("theme") == builtInPreference;
                }
                finally
                {
                    if (modal is { IsVisible: true }) modal.Close();
                    settings.Close(); main.Close(); Close(vm);
                }
            }
            using var reopened = new SqliteOrchestrationEngine(databasePath);
            Require(Saved(reopened, lightName, [(vsName, 0x002b36, true), (nativeName, 0x002b36, true), (lightName, 0xffffff, false)]),
                "independent cold SQLite reopen sees exact three canvas records and selected light theme");
            var restored = Persistent(reopened);
            var reopenedMain = new MainWindow { DataContext = restored, Width = 1080, Height = 720 };
            var reopenedSettings = new SettingsWindow { DataContext = restored.Settings, Width = 920, Height = 760 };
            try
            {
                reopenedMain.Show(); reopenedSettings.Show(reopenedMain); reopenedSettings.Activate();
                Appearance(restored, reopenedSettings);
                WaitFor(() => ExactCanvas(reopenedMain, ThemeVariant.Light, 0xffffff) && Chosen(reopenedSettings, lightName) &&
                    app.RequestedThemeVariant == global, "actual reconstructed main and settings restore exact native canvas");
                ClickReady(reopenedSettings, AppearanceControl<Button>(reopenedSettings, "ResetImportedThemeButton")!);
                WaitFor(() => Canvas(reopenedMain) == baseCanvas && Saved(reopened, null,
                    [(vsName, 0x002b36, true), (nativeName, 0x002b36, true), (lightName, 0xffffff, false)]),
                    "physical Reset restores built-in canvas without removing imports");
            }
            finally { reopenedSettings.Close(); reopenedMain.Close(); Close(restored); }
            Console.WriteLine("native T3 strict canvas accepted: exact v1 dark and light canvas import and local apply, strict refusals, VS Code JSONC and independent durable reopen");
        }
        finally { app.RequestedThemeVariant = previousVariant; }

        static TextBox Input(Window modal) => modal.FindControl<TextBox>("ThemeJsonText")!;
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static bool ExactCanvas(MainWindow window, ThemeVariant variant, uint rgb) =>
            window.RequestedThemeVariant == variant && window.ActualThemeVariant == variant &&
            Canvas(window) == Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        static bool Chosen(SettingsWindow settings, string name) =>
            AppearanceControl<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected &&
            selected.Name == name;
        static bool Saved(SqliteOrchestrationEngine store, string? selected, (string Name, uint Rgb, bool Dark)[] expected)
        {
            if (store.ReadSetting(key) is not { } raw) return false;
            using var payload = JsonDocument.Parse(raw);
            var root = payload.RootElement;
            return root.GetProperty("selectedName").GetString() == selected &&
                root.GetProperty("themes").EnumerateArray().Select(row => (
                    Name: row.GetProperty("name").GetString()!, Rgb: row.GetProperty("canvasRgb").GetUInt32(),
                    Dark: row.GetProperty("isDark").GetBoolean())).SequenceEqual(expected);
        }
        static void Appearance(MainWindowViewModel vm, SettingsWindow settings)
        {
            vm.Settings.OpenPage("Appearance");
            WaitFor(() => AppearanceControl<Button>(settings, "ImportEditorThemeButton") is not null &&
                settings.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.DataContext is SettingRowViewModel { Name: "主题" }),
                "real Appearance settings and ordinary built-in theme selector are mounted");
        }
        static Window OpenImport(SettingsWindow settings)
        {
            ClickReady(settings, AppearanceControl<Button>(settings, "ImportEditorThemeButton")!);
            Window? modal = null;
            WaitFor(() => (modal = settings.OwnedWindows.SingleOrDefault(window =>
                window.IsVisible && window.GetType().Name == "ImportedThemeImportWindow")) is { IsActive: true } &&
                Input(modal).IsEffectivelyVisible && Input(modal).Bounds.Height > 0,
                "physical Import opens the exactly owned native dialog with a mounted JSON input");
            return modal!;
        }
        static void Paste(Window modal, string json)
        {
            var input = Input(modal);
            var point = Center(input, modal);
            modal.MouseMove(point);
            modal.MouseDown(point, MouseButton.Left);
            modal.MouseUp(point, MouseButton.Left);
            WaitFor(() => input.IsFocused, "the actual JSON control owns native paste");
            var mod = ClipboardModifier(Key.V);
            modal.KeyPress(Key.A, mod, PhysicalKey.A, null);
            modal.KeyRelease(Key.A, mod, PhysicalKey.A, null);
            modal.Clipboard!.SetTextAsync(json).GetAwaiter().GetResult();
            modal.KeyPress(Key.V, mod, PhysicalKey.V, null);
            modal.KeyRelease(Key.V, mod, PhysicalKey.V, null);
            WaitFor(() => input.Text == json, "actual clipboard paste produces exact unmodified theme JSON");
        }
        static MainWindowViewModel Persistent(SqliteOrchestrationEngine store)
        {
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            return workspace;
        }
        static void Close(MainWindowViewModel workspace) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        static T? AppearanceControl<T>(SettingsWindow settings, string name) where T : Control =>
            settings.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name && control.IsEffectivelyVisible);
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
