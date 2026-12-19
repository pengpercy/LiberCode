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
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeEditorThemeCanvasFallback()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "desktop.appearance.imported-editor-themes";
        const string untyped = "Untyped", hc = "High contrast";
        const string first = """{"name":"Untyped","colors":{"editor.background":"#fdfdfd","editor.foreground":"#202020"}}""";
        const string second = """{"name":"High contrast","type":"hc-light","colors":{"editor.background":"#ffffff"}}""";
        const string rejectUnknown = """{"name":"Unknown","type":"hc-light","colors":{"editor.background":"#ffffff","workbench.background":"#123456"}}""";
        const string rejectInvalid = """{"name":"Invalid","colors":{"editor.background":"#ffffff","editor.foreground":"#abcd"}}""";
        const string rejectInclude = """{"name":"Include","type":"hc-light","include":"fixture-untouched-child.json","colors":{"editor.background":"#ffffff"}}""";
        using var fixture = new TempInspectorFindDirectory();
        var databasePath = Path.Combine(fixture.Root.FullName, "desktop.sqlite");
        var local = Path.Combine(fixture.Root.FullName, "untyped.json");
        var protectedInclude = Path.Combine(fixture.Root.FullName, "fixture-untouched-child.json");
        File.WriteAllText(local, first, new UTF8Encoding(false));
        File.WriteAllText(protectedInclude, "Not theme metadata. Must stay untouched.", new UTF8Encoding(false));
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
                Require(reader.ReadSetting(key) is null, "the fresh desktop has no imported selection or catalog");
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
                    Require(baseCanvas is not null && global is not null && vm.Settings.CanImportEditorThemes,
                        "the real persisted settings are using a mounted built-in canvas and can import themes");
                    var file = settings.StorageProvider.TryGetFileFromPathAsync(new Uri(local)).GetAwaiter().GetResult();
                    Require(file is not null && file.TryGetLocalPath() == local, "the offline picker will return the actual local file");
                    var chooserCalls = 0;
                    Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> choose = options =>
                    {
                        chooserCalls++;
                        Require(!options.AllowMultiple, "the actual native file chooser remains single-file");
                        return Task.FromResult<IReadOnlyList<IStorageFile>>([file!]);
                    };
                    var settingsType = typeof(SettingsWindow);
                    if (settingsType.GetField("ImportedThemeFileChooser", hidden) is { } field)
                        field.SetValue(settings, choose);
                    else
                        settingsType.GetProperty("ImportedThemeFileChooser", hidden)!.SetValue(settings, choose);

                    modal = OpenImport(settings);
                    ClickReady(modal, modal.FindControl<Button>("BrowseThemeJson")!);
                    WaitFor(() => Input(modal).Text == first && chooserCalls == 1,
                        "the actual Browse action imports the exact type-free frozen local VS Code JSON before commit");
                    Require(reader.ReadSetting(key) is null && Canvas(main) == baseCanvas,
                        "using the real file chooser has not added, applied, or recolored anything");
                    Console.WriteLine("Native editor theme fallback preflight: real Appearance, owned importer and exact untyped local file loaded without writes.");
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    WaitFor(() => !modal.IsVisible || modal.FindControl<TextBlock>("ThemeImportStatus")!.Text is { Length: > 0 },
                        "the actual strict importer accepts or visibly rejects the frozen file");
                    Require(!modal.IsVisible,
                        "W1215 red: the native theme importer must accept the frozen untyped VS Code light canvas with a valid foreground");
                    WaitFor(() => Chosen(settings, untyped) && Saved(reader, null, [(untyped, 0xfdfdfd)]) && Canvas(main) == baseCanvas,
                        "adding the untyped theme creates precisely one durable light canvas without automatically applying it");
                    ClickReady(settings, AppearanceControl<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => LightCanvas(main, 0xfdfdfd) && Saved(reader, untyped, [(untyped, 0xfdfdfd)]),
                        "physical Apply makes only the MainWindow exact #fdfdfd local light canvas");
                    Require(GlobalIntact(), "the application variant and Settings window are not recolored by an imported canvas");

                    modal = OpenImport(settings);
                    Paste(modal, second);
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    WaitFor(() => !modal.IsVisible && Chosen(settings, hc) &&
                        Saved(reader, untyped, [(untyped, 0xfdfdfd), (hc, 0xffffff)]) &&
                        LightCanvas(main, 0xfdfdfd),
                        "the real importer accepts hc-light metadata while keeping previous applied canvas until explicit Apply");
                    ClickReady(settings, AppearanceControl<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => LightCanvas(main, 0xffffff) && Saved(reader, hc, [(untyped, 0xfdfdfd), (hc, 0xffffff)]),
                        "physical Apply renders exact #ffffff in the local light canvas and persists the exact selected theme");
                    var unchanged = reader.ReadSetting(key);
                    Require(GlobalIntact() && chooserCalls == 1, "both import routes were local and application-wide Settings appearance is unchanged");

                    foreach (var rejected in new[] { rejectUnknown, rejectInvalid, rejectInclude })
                    {
                        modal = OpenImport(settings);
                        Require(modal.FindControl<TextBlock>("ThemeImportStatus")!.Text is null or "",
                            "a fresh owned dialog has no earlier rejection result");
                        Paste(modal, rejected);
                        ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                        var status = modal.FindControl<TextBlock>("ThemeImportStatus")!;
                        WaitFor(() => modal.IsVisible && status.IsEffectivelyVisible && status.Text is { Length: > 0 },
                            "real Add refuses unknown/invalid/external-include metadata in the still-owned dialog");
                        Require(Input(modal).Text == rejected && reader.ReadSetting(key) == unchanged &&
                            LightCanvas(main, 0xffffff) && GlobalIntact(),
                            "a refusal preserves exact active canvas, entire catalog, paste input, and unrelated palette");
                        modal.Close();
                    }
                    Require(File.ReadAllText(protectedInclude) == "Not theme metadata. Must stay untouched." &&
                        File.ReadAllText(local) == first, "imports do not modify either source file");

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
            Require(Saved(reopened, hc, [(untyped, 0xfdfdfd), (hc, 0xffffff)]),
                "independent SQLite reopen sees exactly two light canvas records and selection");
            var restored = Persistent(reopened);
            var reopenedMain = new MainWindow { DataContext = restored, Width = 1080, Height = 720 };
            var reopenedSettings = new SettingsWindow { DataContext = restored.Settings, Width = 920, Height = 760 };
            try
            {
                reopenedMain.Show(); reopenedSettings.Show(reopenedMain); reopenedSettings.Activate();
                Appearance(restored, reopenedSettings);
                WaitFor(() => LightCanvas(reopenedMain, 0xffffff) && Chosen(reopenedSettings, hc) &&
                    app.RequestedThemeVariant == global, "real reconstructed Settings and MainWindow restore exact white light canvas locally");
                ClickReady(reopenedSettings, AppearanceControl<Button>(reopenedSettings, "ResetImportedThemeButton")!);
                WaitFor(() => Canvas(reopenedMain) == baseCanvas && app.RequestedThemeVariant == global &&
                    Saved(reopened, null, [(untyped, 0xfdfdfd), (hc, 0xffffff)]),
                    "real Reset restores the built-in canvas without removing either accepted theme or changing global variant");
            }
            finally { reopenedSettings.Close(); reopenedMain.Close(); Close(restored); }
            Console.WriteLine("Native editor theme fallback accepted: exact untyped and hc-light canvases, local palette only, strict refusals and durable reopen.");
        }
        finally { app.RequestedThemeVariant = previousVariant; }

        static TextBox Input(Window modal) => modal.FindControl<TextBox>("ThemeJsonText")!;
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static bool LightCanvas(MainWindow window, uint rgb) => window.RequestedThemeVariant == ThemeVariant.Light &&
            window.ActualThemeVariant == ThemeVariant.Light &&
            Canvas(window) == Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        static bool Chosen(SettingsWindow settings, string name) =>
            AppearanceControl<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected &&
            selected.Name == name && !selected.IsDark;
        static bool Saved(SqliteOrchestrationEngine store, string? selected, (string Name, uint Rgb)[] expected)
        {
            if (store.ReadSetting(key) is not { } raw) return false;
            using var payload = JsonDocument.Parse(raw);
            var root = payload.RootElement;
            return root.GetProperty("selectedName").GetString() == selected &&
                root.GetProperty("themes").EnumerateArray().Select(row => (
                    Name: row.GetProperty("name").GetString()!, Rgb: row.GetProperty("canvasRgb").GetUInt32())).SequenceEqual(expected) &&
                root.GetProperty("themes").EnumerateArray().All(row => row.GetProperty("isDark").ValueKind == JsonValueKind.False);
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
