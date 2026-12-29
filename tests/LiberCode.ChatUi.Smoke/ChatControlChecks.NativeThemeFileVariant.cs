using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen vscodeThemeImport.test.ts:185, bounded native canvas variant
    // only. No source file path, CSS, registry schema or auto-Apply change.
    internal static void NativeThemeFileVariant()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "desktop.appearance.imported-editor-themes";
        const string original = "Dracula", variant = "Dracula Soft";
        const uint originalRgb = 0x282a36, variantRgb = 0x22232e;
        var directory = Directory.CreateTempSubdirectory("lc-theme-file-variant-");
        var database = Path.Combine(directory.FullName, "fixture.sqlite");
        var firstJson = Json("#282a36");
        var secondJson = Json("#22232e");
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        Color? builtIn = null;
        string? committed = null;
        try
        {
            using (var store = new SqliteOrchestrationEngine(database))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var workspace = Open(store);
                var vm = workspace.Settings;
                var main = new MainWindow { Width = 1080, Height = 720, DataContext = workspace };
                var settings = new SettingsWindow { Width = 1050, Height = 760, DataContext = vm };
                string? nextPath = null;
                var browseCalls = 0;
                Func<FilePickerOpenOptions, Task<IReadOnlyList<IStorageFile>>> choose = options =>
                {
                    browseCalls++;
                    Require(!options.AllowMultiple, "existing real Browse still requests only one explicitly selected file");
                    if (nextPath is not { } path) return Task.FromResult<IReadOnlyList<IStorageFile>>([]);
                    var file = settings.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult();
                    Require(file is not null && file.TryGetLocalPath() == path && file.Name == Path.GetFileName(path),
                        "fixture chooser returns a real local storage file with exact selected basename");
                    return Task.FromResult<IReadOnlyList<IStorageFile>>([file!]);
                };
                typeof(SettingsWindow).GetProperty("ImportedThemeFileChooser", hidden)!.SetValue(settings, choose);
                main.Show(); settings.Show(main); settings.Activate();
                try
                {
                    vm.OpenPage("Appearance");
                    WaitFor(() => settings.IsActive && Named<ComboBox>(settings, "ImportedThemeSelector") is not null &&
                        Canvas(main) is not null, "actual native Appearance with built-in canvas and imported theme selector");
                    builtIn = Canvas(main);
                    Require(vm.ImportedEditorThemes.Count == 0 && observer.ReadSetting(key) is null,
                        "fresh persistent registry starts empty");
                    var first = Browse("dracula.json", firstJson);
                    Require(observer.ReadSetting(key) is null, "physical Browse does not save the theme");
                    Press(first, Named<Button>(first, "AddImportedTheme")!);
                    WaitFor(() => !first.IsVisible && settings.IsActive && Exact(observer.ReadSetting(key), false, null),
                        "physical first file import uses exact declared name and color");
                    Require(Canvas(main) == builtIn && vm.ActiveImportedEditorTheme is null,
                        "first import does not automatically Apply");

                    var second = Browse("dracula-soft.json", secondJson);
                    var before = observer.ReadSetting(key)!;
                    Require(ReadTheme(firstJson) == new ImportedEditorTheme(original, originalRgb) &&
                        ReadTheme(secondJson) == new ImportedEditorTheme(original, variantRgb) &&
                        vm.ImportedEditorThemes.SequenceEqual([new ImportedEditorTheme(original, originalRgb)]) &&
                        Named<TextBox>(second, "ThemeJsonText")?.Text == secondJson &&
                        string.IsNullOrEmpty(Named<TextBlock>(second, "ThemeImportStatus")?.Text) &&
                        browseCalls == 2 && second.IsActive && Exact(before, false, null),
                        "two actual valid browsed VS Code files have one declared canonical name but distinct literal canvas colors");
                    Console.WriteLine("Native theme file variant preflight: real selected dracula.json and dracula-soft.json, same parsed Dracula name, distinct valid canvas, no autosave or Apply.");
                    Press(second, Named<Button>(second, "AddImportedTheme")!);
                    WaitFor(() => !second.IsVisible || Duplicate(second),
                        "physical variant Add either accepts distinct source-derived name or shows exact existing duplicate refusal");
                    if (second.IsVisible && Duplicate(second) && observer.ReadSetting(key) == before)
                        Console.WriteLine("Native theme file variant old outcome: second real valid source file is refused solely because the declared name collides.");
                    Require(!second.IsVisible && Exact(observer.ReadSetting(key), true, null),
                        "native theme file variant red: distinct safe filename must preserve both actual canvas variants");
                    WaitFor(() => settings.IsActive && Named<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme
                        { Name: variant, CanvasRgb: variantRgb } && Canvas(main) == builtIn,
                        "new variant is selected in Appearance but built-in canvas stays applied");
                    Require(vm.ActiveImportedEditorTheme is null && vm.ImportedEditorThemes.SequenceEqual([
                        new ImportedEditorTheme(original, originalRgb), new ImportedEditorTheme(variant, variantRgb)]),
                        "two exact durable native names and colors remain separate");

                    Reject(Browse("dracula-soft.json", secondJson), "same selected source variant cannot overwrite itself");
                    Reject(Browse("dracula-same.json", firstJson), "same original name and canvas is still duplicate, despite a different safe filename");
                    Reject(Browse("other-variant.json", Json("#203040")), "unrelated safe filename cannot rename a declared family");
                    Reject(Browse("dracula_bad.json", Json("#203040")), "noncanonical filename cannot rename a declared family");
                    var paste = OpenImporter();
                    Paste(paste, Json("#203040"));
                    Reject(paste, "pasted duplicate name still refuses without source provenance");
                    var edited = Browse("dracula-edited.json", Json("#203040"));
                    Paste(edited, Json("#405060"));
                    Paste(edited, Json("#203040"));
                    Reject(edited, "real edited then restored exact text retires the file-source receipt");
                    var canceled = Browse("dracula-stale.json", Json("#203040"));
                    var call = browseCalls;
                    nextPath = null;
                    Press(canceled, Named<Button>(canceled, "BrowseThemeJson")!);
                    WaitFor(() => browseCalls == call + 1 && Named<Button>(canceled, "AddImportedTheme")?.IsEffectivelyEnabled == true &&
                        Named<TextBox>(canceled, "ThemeJsonText")?.Text == Json("#203040"),
                        "canceled actual second Browse leaves previous editable text but retires prior file receipt");
                    Reject(canceled, "canceled replacement Browse does not reuse previously selected basename");
                    const string native = """{"version":1,"name":"Dracula","appearance":"dark","colors":{"canvas":"#203040"}}""";
                    Require(ReadTheme(native) == new ImportedEditorTheme(original, 0x203040),
                        "strict native canvas input is independently valid");
                    Reject(Browse("dracula-native.json", native), "strict native T3 format retains exact duplicate-name refusal");

                    // A newer independent writer can add unknown metadata
                    // without changing the visible current family or revision.
                    // The new collision-only branch must refuse to reserialize
                    // that raw extended registry, even after real file Browse.
                    using (var peer = new SqliteOrchestrationEngine(database))
                    {
                        var canonical = observer.ReadSetting(key)!;
                        var extended = JsonNode.Parse(canonical)!.AsObject();
                        extended["themes"]!.AsArray()[0]!.AsObject()["futureMetadata"] = new JsonObject { ["version"] = 2 };
                        var futureRaw = extended.ToJsonString();
                        Require(extended["revision"]!.GetValue<Guid>() == JsonNode.Parse(canonical)!["revision"]!.GetValue<Guid>() &&
                            Exact(futureRaw, true, null) && peer.TryTransformSetting(key, raw => raw == canonical ? futureRaw : null, timeoutSeconds: 1) &&
                            peer.ReadSetting(key) == futureRaw, "independent writer preserves revision while adding unknown theme metadata");
                        Reject(Browse("dracula-future.json", Json("#405060")), "new collision variant refuses noncanonical raw from a newer writer");
                        Require(peer.ReadSetting(key) == futureRaw && peer.TryTransformSetting(key, raw => raw == futureRaw ? canonical : null, timeoutSeconds: 1),
                            "physical duplicate refusal preserves all peer metadata bytes; independent fixture restores canonical snapshot");
                    }
                    Console.WriteLine("Native theme file variant raw guard: independent same-revision future metadata refused and preserved byte-for-byte.");
                    Console.WriteLine("Native theme file variant controls: same source, same color, invalid family/name, paste, edited ABA, canceled browse and native format duplicate refusals preserve raw registry and Apply state.");
                    Require(Named<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme { Name: variant },
                        "refused sources never change selected variant");
                    Press(settings, Named<Button>(settings, "ApplyImportedThemeButton")!);
                    WaitFor(() => Canvas(main) == Color.FromRgb(0x22, 0x23, 0x2e) &&
                        Exact(observer.ReadSetting(key), true, variant) && vm.ActiveImportedEditorTheme?.Name == variant,
                        "physical Apply selects only the exact added variant and leaves first canvas unchanged");
                    committed = observer.ReadSetting(key);
                    Require(committed is not null && !committed.Contains(directory.FullName, StringComparison.Ordinal) &&
                        !committed.Contains("dracula-soft.json", StringComparison.Ordinal),
                        "existing registry format stores canonical names and colors, not source filename/path");

                    Window OpenImporter()
                    {
                        Press(settings, Named<Button>(settings, "ImportEditorThemeButton")!);
                        Window? modal = null;
                        WaitFor(() => (modal = settings.OwnedWindows.SingleOrDefault(window =>
                            window.IsVisible && window.IsActive && window is ImportedThemeImportWindow)) is not null,
                            "physical Import opens exact owned real modal");
                        return modal!;
                    }
                    Window Browse(string filename, string raw)
                    {
                        var path = Path.Combine(directory.FullName, filename);
                        File.WriteAllText(path, raw, new UTF8Encoding(false));
                        var modal = OpenImporter();
                        nextPath = path;
                        var call = browseCalls;
                        Press(modal, Named<Button>(modal, "BrowseThemeJson")!);
                        WaitFor(() => browseCalls == call + 1 && Named<Button>(modal, "AddImportedTheme")?.IsEffectivelyEnabled == true &&
                            Named<TextBox>(modal, "ThemeJsonText")?.Text == raw,
                            "actual Browse loaded exact real local file content before explicit Add");
                        return modal;
                    }
                    void Reject(Window modal, string description)
                    {
                        var raw = observer.ReadSetting(key)!;
                        Require(Exact(raw, true, null) && string.IsNullOrEmpty(Named<TextBlock>(modal, "ThemeImportStatus")?.Text),
                            "independent valid durable state before duplicate attempt");
                        Press(modal, Named<Button>(modal, "AddImportedTheme")!);
                        WaitFor(() => modal.IsVisible && Duplicate(modal), description);
                        Require(observer.ReadSetting(key) == raw && Exact(raw, true, null) && Canvas(main) == builtIn &&
                            vm.ActiveImportedEditorTheme is null && vm.ImportedEditorThemes.Count == 2,
                            "rejected duplicate leaves exact raw registry and canvas unchanged");
                        modal.Close();
                        WaitFor(() => !modal.IsVisible && settings.IsActive, "rejected dialog returns to existing Appearance");
                    }
                }
                finally
                {
                    foreach (var modal in settings.OwnedWindows.Where(window => window.IsVisible).ToArray()) modal.Close();
                    settings.Close(); main.Close(); Close(workspace);
                }
            }

            using var reopened = new SqliteOrchestrationEngine(database);
            Require(committed is not null && reopened.ReadSetting(key) == committed && Exact(committed, true, variant),
                "fresh independent SQLite reopening observes identical exact two canonical names and chosen variant");
            var restored = Open(reopened);
            var reopenedMain = new MainWindow { Width = 1080, Height = 720, DataContext = restored };
            var reopenedSettings = new SettingsWindow { Width = 1050, Height = 760, DataContext = restored.Settings };
            reopenedMain.Show(); reopenedSettings.Show(reopenedMain); reopenedSettings.Activate();
            try
            {
                restored.Settings.OpenPage("Appearance");
                WaitFor(() => reopenedSettings.IsActive && Named<ComboBox>(reopenedSettings, "ImportedThemeSelector")?.SelectedItem
                    is ImportedEditorTheme { Name: variant, CanvasRgb: variantRgb } &&
                    Canvas(reopenedMain) == Color.FromRgb(0x22, 0x23, 0x2e),
                    "actual independent reopened Appearance and MainWindow restore exact chosen variant");
                Press(reopenedSettings, Named<Button>(reopenedSettings, "ResetImportedThemeButton")!);
                WaitFor(() => Canvas(reopenedMain) == builtIn && Exact(reopened.ReadSetting(key), true, null),
                    "physical Reset restores original built-in canvas while retaining both entries");
                Console.WriteLine("Native theme file variant accepted: exact Dracula and Dracula Soft distinct source canvases, physical Apply and independent durable reopen/reset, no source path or override.");
            }
            finally { reopenedSettings.Close(); reopenedMain.Close(); Close(restored); }
        }
        finally
        {
            app.RequestedThemeVariant = previousVariant;
            directory.Delete(recursive: true);
        }

        static MainWindowViewModel Open(SqliteOrchestrationEngine store)
        {
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            return workspace;
        }
        static void Close(MainWindowViewModel workspace) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        static string Json(string rgb) => """{"name":"Dracula","type":"dark","colors":{"editor.background":"RGB","editor.foreground":"#f8f8f2"}}""".Replace("RGB", rgb, StringComparison.Ordinal);
        static ImportedEditorTheme? ReadTheme(string source)
        {
            var parser = typeof(ImportedEditorTheme).GetMethod("TryRead", BindingFlags.Static | BindingFlags.NonPublic)!;
            object?[] arguments = [(ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(source), null];
            return parser.Invoke(null, arguments) is true ? arguments[1] as ImportedEditorTheme : null;
        }
        static bool Exact(string? raw, bool two, string? selected)
        {
            if (raw is null) return false;
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            var names = root.GetProperty("themes").EnumerateArray().Select(item =>
                (item.GetProperty("name").GetString(), item.GetProperty("canvasRgb").GetUInt32())).ToArray();
            return root.GetProperty("selectedName").GetString() == selected &&
                names.SequenceEqual(two ? [(original, originalRgb), (variant, variantRgb)] : [(original, originalRgb)]);
        }
        static bool Duplicate(Window modal) => Named<TextBlock>(modal, "ThemeImportStatus")?.Text is
            "无法保存主题，名称可能重复。" or "Could not save the theme. The name may already be in use.";
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static T? Named<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
        static void Paste(Window modal, string raw)
        {
            var box = Named<TextBox>(modal, "ThemeJsonText")!;
            Press(modal, box);
            WaitFor(() => box.IsFocused, "actual theme JSON text owns input");
            var clipboard = modal.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard");
            clipboard.SetTextAsync(raw).GetAwaiter().GetResult();
            var gesture = Application.Current!.PlatformSettings!.HotkeyConfiguration.SelectAll.First(item => item.Key == Key.A);
            var select = gesture.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
            modal.KeyPress(Key.A, select, PhysicalKey.A, null); modal.KeyRelease(Key.A, select, PhysicalKey.A, null);
            var paste = ClipboardModifier(Key.V);
            modal.KeyPress(Key.V, paste, PhysicalKey.V, null); modal.KeyRelease(Key.V, paste, PhysicalKey.V, null);
            WaitFor(() => box.Text == raw, "physical JSON paste writes exact authored text");
        }
        static void Press(Window window, Control control)
        {
            window.Activate(); control.BringIntoView();
            Point? target = null;
            WaitFor(() =>
            {
                if (!window.IsActive || !control.IsEffectivelyEnabled || !control.IsEffectivelyVisible) return false;
                foreach (var y in new[] { .5, .25, .75 })
                foreach (var x in new[] { .5, .25, .75 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is { } point &&
                        point.X >= 0 && point.Y >= 0 && point.X < window.ClientSize.Width && point.Y < window.ClientSize.Height &&
                        window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                    { target = point; return true; }
                return false;
            }, "actual mounted theme control owns physical pointer");
            var at = target ?? throw new InvalidOperationException("Expected exact native theme pointer target");
            window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(110);
        }
    }
}
