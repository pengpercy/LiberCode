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
    internal static void NativeVsCodeLiteralThemeRoles(bool fromFile)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "desktop.appearance.imported-editor-themes";
        const string themeName = "pierre-dark-soft";
        const uint importedRgb = 0x171717;
        // Exact frozen VSCODE_DARK document JSON, not a reduced editor-only object.
        const string frozen = """
            {
              "name": "pierre-dark-soft",
              "type": "dark",
              "colors": {
                "editor.background": "#171717",
                "editor.foreground": "#d4d4d4",
                "foreground": "#d4d4d4",
                "sideBar.background": "#101010",
                "sideBar.foreground": "#8a8a8a",
                "sideBar.border": "#1d1d1d",
                "focusBorder": "#69b1ff",
                "button.background": "#69b1ff",
                "button.foreground": "#171717",
                "input.border": "#2c2c2c",
                "input.placeholderForeground": "#525252",
                "terminal.background": "#101010",
                "terminal.foreground": "#8a8a8a",
                "list.hoverBackground": "#1f3e5e59",
                "list.activeSelectionBackground": "#1f3e5e99"
              },
              "tokenColors": []
            }
            """;
        var keys = new[] { "PrimaryTextBrush", "ChatProseBrush", "SidebarBackgroundBrush",
            "TerminalBackgroundBrush", "TerminalDrawerBackgroundBrush", "AccentBrush", "HoverBrush", "ActiveSessionRowBrush" };
        using var fixture = new TempInspectorFindDirectory();
        var database = Path.Combine(fixture.Root.FullName, "desktop.sqlite");
        var local = Path.Combine(fixture.Root.FullName, "pierre-dark-soft.json");
        var protectedInclude = Path.Combine(fixture.Root.FullName, "fixture-untouched-child.json");
        File.WriteAllText(local, frozen, new UTF8Encoding(false));
        File.WriteAllText(protectedInclude, "Not theme metadata. Must stay untouched.", new UTF8Encoding(false));
        var originalFile = File.ReadAllBytes(local);
        var originalInclude = File.ReadAllBytes(protectedInclude);
        var app = Application.Current!;
        var priorVariant = app.RequestedThemeVariant;
        Color? builtIn = null;
        ThemeVariant? global = null;
        try
        {
            using (var store = new SqliteOrchestrationEngine(database))
            using (var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                Require(observer.ReadSetting(key) is null, "fresh independent theme registry");
                var vm = Persistent(store);
                var main = new MainWindow { DataContext = vm, Width = 1080, Height = 720 };
                var settings = new SettingsWindow { DataContext = vm.Settings, Width = 920, Height = 760 };
                Window? modal = null;
                try
                {
                    main.Show(); settings.Show(main); settings.Activate();
                    Appearance(vm, settings);
                    builtIn = Canvas(main);
                    global = app.RequestedThemeVariant;
                    var mainVariant = main.ActualThemeVariant;
                    var settingsVariant = settings.ActualThemeVariant;
                    var settingsColor = (settings.Background as ISolidColorBrush)?.Color;
                    var preference = observer.ReadSetting("theme");
                    var originalRoles = Palette(main, mainVariant);
                    var nativeDarkRoles = Palette(main, ThemeVariant.Dark);
                    Require(builtIn is not null && global is not null && vm.Settings.CanImportEditorThemes &&
                        nativeDarkRoles["PrimaryTextBrush"] != Color.FromRgb(0xd4, 0xd4, 0xd4) &&
                        nativeDarkRoles["SidebarBackgroundBrush"] != Color.FromRgb(0x10, 0x10, 0x10) &&
                        nativeDarkRoles["TerminalBackgroundBrush"] != Color.FromRgb(0x10, 0x10, 0x10),
                        "mounted native palette provides distinguishing text, sidebar and terminal role witnesses");

                    var browseCalls = 0;
                    if (fromFile)
                    {
                        var file = settings.StorageProvider.TryGetFileFromPathAsync(new Uri(local)).GetAwaiter().GetResult();
                        Require(file is not null && file.TryGetLocalPath() == local,
                            "offline picker supplies exactly the selected ordinary local frozen file");
                        Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> choose = options =>
                        {
                            browseCalls++;
                            Require(!options.AllowMultiple, "existing native picker remains single-file");
                            return Task.FromResult<IReadOnlyList<IStorageFile>>([file!]);
                        };
                        var type = typeof(SettingsWindow);
                        if (type.GetField("ImportedThemeFileChooser", hidden) is { } field) field.SetValue(settings, choose);
                        else type.GetProperty("ImportedThemeFileChooser", hidden)!.SetValue(settings, choose);
                    }

                    modal = OpenImport(settings);
                    var clearCanvasOnly = modal.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                        block.Text is "粘贴主题 JSONC，或选择本地文件。仅应用工作区画布颜色；其他受支持颜色不会保存或应用。" or
                        "Paste theme JSONC or choose a local file. Only the workspace canvas color is applied; other supported colors are not saved or applied.");
                    if (fromFile) ClickReady(modal, modal.FindControl<Button>("BrowseThemeJson")!);
                    else Paste(modal, frozen);
                    WaitFor(() => Input(modal).Text == frozen && browseCalls == (fromFile ? 1 : 0),
                        "actual input route obtains exact frozen 15-color VS Code literal JSON");
                    Require(observer.ReadSetting(key) is null && Canvas(main) == builtIn && MatchesPalette(main, originalRoles),
                        "reading/pasting the frozen document never saves or applies it");
                    Require(modal.IsVisible && modal.IsActive &&
                        ReferenceEquals(modal.Owner, settings) &&
                        (modal.FindControl<TextBlock>("ThemeImportStatus")!.Text is "" or null) &&
                        modal.FindControl<Button>("AddImportedTheme") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                        "exact owned import modal is ready for physical Add, with no prior status");
                    Console.WriteLine("Native VSCode literal roles preflight: real Appearance and actual exact frozen 15-color JSON input without writes.");
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    WaitFor(() => !modal.IsVisible || modal.FindControl<TextBlock>("ThemeImportStatus")!.Text is { Length: > 0 },
                        "actual Add resolves the exact frozen palette document");
                    if (modal.IsVisible)
                    {
                        var refused = modal.FindControl<TextBlock>("ThemeImportStatus")!;
                        Require(modal.IsActive && ReferenceEquals(modal.Owner, settings) &&
                            refused.IsEffectivelyVisible && (refused.Text is
                                "The theme is invalid or has unsupported fields." or "主题无效或包含不支持的字段。") &&
                            Input(modal).Text == frozen && browseCalls == (fromFile ? 1 : 0) &&
                            observer.ReadSetting(key) is null && Canvas(main) == builtIn &&
                            MatchesPalette(main, originalRoles) && GlobalIntact() &&
                            File.ReadAllBytes(local).SequenceEqual(originalFile) &&
                            File.ReadAllBytes(protectedInclude).SequenceEqual(originalInclude),
                            "OLD refusal is exact parser rejection after the physical full frozen Add without unrelated state changes");
                        Console.WriteLine("Native VSCode literal roles OLD red: existing canvas importer must accept the frozen bounded literal metadata document");
                    }
                    Require(!modal.IsVisible,
                        "Native VSCode literal roles OLD red: existing canvas importer must accept the frozen bounded literal metadata document");
                    WaitFor(() => Chosen(settings) && Saved(observer, null) && Canvas(main) == builtIn &&
                        MatchesPalette(main, originalRoles), "explicit Add persists one canvas record without applying it");
                    Require(clearCanvasOnly && GlobalIntact(),
                        "actual import modal explicitly identifies canvas-only semantics and unrelated global appearance stays unchanged");
                    Console.WriteLine("Native VSCode literal roles Add: exact frozen 15 literal fields accepted, only declared canvas persisted, no automatic Apply.");

                    ClickReady(settings, AppearanceControl<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => main.RequestedThemeVariant == ThemeVariant.Dark && main.ActualThemeVariant == ThemeVariant.Dark &&
                        Canvas(main) == Color.FromRgb(0x17, 0x17, 0x17) && Saved(observer, themeName) &&
                        MatchesPalette(main, nativeDarkRoles),
                        "physical Apply selects existing native dark variant and exact canvas, not imported text/sidebar/terminal/accent/list roles");
                    Require(GlobalIntact(), "global application variant, settings palette and preference unchanged");
                    var raw = observer.ReadSetting(key);

                    var rejected = new[]
                    {
                        // Unknown role, unsupported alpha on an opaque role,
                        // malformed literal, duplicates in both forms, and
                        // metadata/path-like include remain outside admission.
                        frozen.Replace("\"editor.foreground\"", "\"workbench.background\"", StringComparison.Ordinal),
                        frozen.Replace("\"focusBorder\": \"#69b1ff\"", "\"focusBorder\": \"#69b1ff99\"", StringComparison.Ordinal),
                        frozen.Replace("#1f3e5e59", "#1f3e5e5g", StringComparison.Ordinal),
                        frozen.Replace("\"editor.foreground\": \"#d4d4d4\",", "\"editor.background\": \"#d4d4d4\",", StringComparison.Ordinal),
                        frozen.Replace("\"list.activeSelectionBackground\"", "\"list.hoverBackground\"", StringComparison.Ordinal),
                        frozen.Replace("\"type\": \"dark\",", "\"include\": \"fixture-untouched-child.json\",", StringComparison.Ordinal),
                        frozen.Replace("\"tokenColors\": []", "\"tokenColors\": [{\"scope\":\"comment\",\"settings\":{\"foreground\":\"url(example)\"}}]", StringComparison.Ordinal),
                        "{\"version\":1,\"name\":\"Strict native\",\"appearance\":\"dark\",\"colors\":{\"canvas\":\"#171717\",\"text\":\"#d4d4d4\"}}",
                    };
                    Require(rejected.Distinct(StringComparer.Ordinal).Count() == rejected.Length &&
                        rejected.All(value => value != frozen), "each negative fixture is distinct and materially malformed or unsupported");
                    foreach (var value in rejected)
                    {
                        modal = OpenImport(settings);
                        Paste(modal, value);
                        ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                        var status = modal.FindControl<TextBlock>("ThemeImportStatus")!;
                        WaitFor(() => modal.IsVisible && status.IsEffectivelyVisible && status.Text is
                            "主题无效或包含不支持的字段。" or "The theme is invalid or has unsupported fields.",
                            "actual Add rejects malformed, unknown, duplicate, alpha misuse, unsafe token/include or non-canvas native metadata");
                        Require(Input(modal).Text == value && observer.ReadSetting(key) == raw &&
                            Canvas(main) == Color.FromRgb(0x17, 0x17, 0x17) && MatchesPalette(main, nativeDarkRoles) && GlobalIntact(),
                            "invalid source is visibly refused and exact original applied registry and local/global palette remain unchanged");
                        modal.Close();
                    }
                    // The same exact theme name remains subject to the existing
                    // duplicate/registry CAS route (clipboard input has no file provenance).
                    modal = OpenImport(settings);
                    Paste(modal, frozen);
                    ClickReady(modal, modal.FindControl<Button>("AddImportedTheme")!);
                    var duplicate = modal.FindControl<TextBlock>("ThemeImportStatus")!;
                    WaitFor(() => modal.IsVisible && duplicate.IsEffectivelyVisible && duplicate.Text is
                        "无法保存主题，名称可能重复。" or "Could not save the theme. The name may already be in use.",
                        "exact valid document still reaches existing duplicate-name rejection, not parsing failure");
                    Require(observer.ReadSetting(key) == raw && MatchesPalette(main, nativeDarkRoles),
                        "duplicate cannot replace raw registry or alter imported canvas ownership");
                    modal.Close();
                    Require(File.ReadAllBytes(local).SequenceEqual(originalFile) &&
                        File.ReadAllBytes(protectedInclude).SequenceEqual(originalInclude), "both local fixture files remain immutable");
                    Console.WriteLine("Native VSCode literal roles refusals: unknown/duplicate/malformed/alpha/include/native type and valid-name collision preserve exact registry and palette.");

                    ClickReady(settings, AppearanceControl<Button>(settings, "ResetImportedThemeButton")!);
                    WaitFor(() => Canvas(main) == builtIn && main.ActualThemeVariant == mainVariant &&
                        MatchesPalette(main, originalRoles) && Saved(observer, null) && GlobalIntact(),
                        "physical Reset restores original built-in canvas/palette and keeps the exact one canvas catalog record");
                    Console.WriteLine("Native VSCode literal roles accepted: frozen canvas-only import, actual Add/Apply/Reset, immutable source, independent SQLite and existing palette boundaries.");
                    bool GlobalIntact() => app.RequestedThemeVariant == global && settings.ActualThemeVariant == settingsVariant &&
                        (settings.Background as ISolidColorBrush)?.Color == settingsColor && observer.ReadSetting("theme") == preference;
                }
                finally
                {
                    if (modal is { IsVisible: true }) modal.Close();
                    settings.Close(); main.Close(); Close(vm);
                }
            }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(Saved(reopened, null) && File.ReadAllBytes(local).SequenceEqual(originalFile) &&
                File.ReadAllBytes(protectedInclude).SequenceEqual(originalInclude),
                "independent fresh SQLite reopen retains precisely the canvas-only catalog and reset selection");
        }
        finally { app.RequestedThemeVariant = priorVariant; }

        Dictionary<string, Color> Palette(MainWindow window, ThemeVariant variant)
        {
            var result = new Dictionary<string, Color>(StringComparer.Ordinal);
            foreach (var role in keys)
            {
                Require(window.TryFindResource(role, variant, out var value) && value is ISolidColorBrush,
                    "mounted MainWindow has exact native palette resource " + role);
                result.Add(role, ((ISolidColorBrush)value!).Color);
            }
            return result;
        }
        bool MatchesPalette(MainWindow window, Dictionary<string, Color> expected) =>
            Palette(window, window.ActualThemeVariant).All(pair => expected[pair.Key] == pair.Value);
        static TextBox Input(Window modal) => modal.FindControl<TextBox>("ThemeJsonText")!;
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static bool Chosen(SettingsWindow settings) =>
            AppearanceControl<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected &&
            selected.Name == themeName && selected.IsDark && selected.CanvasRgb == importedRgb;
        static bool Saved(SqliteOrchestrationEngine store, string? selection)
        {
            if (store.ReadSetting(key) is not { } raw) return false;
            using var payload = JsonDocument.Parse(raw);
            var root = payload.RootElement;
            var themes = root.GetProperty("themes");
            return root.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "revision", "selectedName", "themes" }) &&
                root.GetProperty("revision").TryGetGuid(out var revision) && revision != Guid.Empty &&
                root.GetProperty("selectedName").GetString() == selection && themes.GetArrayLength() == 1 &&
                themes[0].EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal)
                    .SequenceEqual(new[] { "canvasRgb", "isDark", "name" }) &&
                themes[0].GetProperty("name").GetString() == themeName &&
                themes[0].GetProperty("canvasRgb").GetUInt32() == importedRgb &&
                themes[0].GetProperty("isDark").GetBoolean();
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
