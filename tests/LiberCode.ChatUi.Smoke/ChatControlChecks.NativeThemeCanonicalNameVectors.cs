using System.Reflection;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen themePalette.test.ts:55. The native registry uses the normalized
    // display name as key, not an opaque web theme ID. Exercise both original
    // Unicode vectors through the actual local importer and duplicate guard.
    internal static void NativeThemeCanonicalNameVectors()
    {
        const string storageKey = "desktop.appearance.imported-editor-themes";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-theme-name-vectors-");
        var path = Path.Combine(fixture.FullName, "fixture.sqlite");
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        try
        {
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var workspace = new MainWindowViewModel(store);
            var model = workspace.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model, null);
            var main = new MainWindow { DataContext = workspace, Width = 1080, Height = 720 };
            var settings = new SettingsWindow { DataContext = model, Width = 1050, Height = 760 };
            main.Show(); settings.Show(main); settings.Activate();
            try
            {
                model.OpenPage("Appearance");
                Wait(() => settings.IsActive && Named<ComboBox>(settings, "ImportedThemeSelector") is not null && Canvas(main) is not null,
                    "actual native Appearance and built-in canvas mounted");
                var originalCanvas = Canvas(main);
                Require(observer.ReadSetting(storageKey) is null && model.ImportedEditorThemes.Count == 0,
                    "disposable independent registry starts empty");
                var vectors = new[]
                {
                    (Raw: "Cafe\u0301 Noir", Canonical: "Caf\u00e9 Noir", Canvas: "#203040", DuplicateCanvas: "#abcdef", Rgb: 0x203040u, DuplicateRgb: 0xabcdefu),
                    (Raw: "\u30c6\u3099\u30de", Canonical: "\u30c7\u30de", Canvas: "#405060", DuplicateCanvas: "#fedcba", Rgb: 0x405060u, DuplicateRgb: 0xfedcbau),
                };
                var accepted = new List<(string Name, uint Canvas)>();
                foreach (var vector in vectors)
                {
                    Require(vector.Raw != vector.Canonical && vector.Raw.Length != vector.Canonical.Length,
                        "frozen Unicode inputs really have distinct UTF-16 spellings");
                    var modal = OpenImporter();
                    PasteJson(modal, Json(vector.Raw, vector.Canvas));
                    Press(modal, Named<Button>(modal, "AddImportedTheme")!);
                    accepted.Add((vector.Canonical, vector.Rgb));
                    Wait(() => !modal.IsVisible && settings.IsActive && observer.ReadSetting(storageKey) is { } raw && Exact(raw),
                        "physical decomposed-name Add creates exactly one normalized native entry");
                    var beforeDuplicate = observer.ReadSetting(storageKey)!;
                    Require(model.ImportedEditorThemes.Select(theme => (theme.Name, theme.CanvasRgb)).SequenceEqual(accepted) &&
                        model.ActiveImportedEditorTheme is null && Canvas(main) == originalCanvas,
                        "native key is canonical, distinct canvas remains, no automatic Apply");
                    var duplicateJson = Json(vector.Canonical, vector.DuplicateCanvas);
                    // Read only the synthetic candidate through the same
                    // production parser before testing the physical Add. A
                    // malformed theme must not count as a duplicate refusal.
                    Require(ReadTheme(Json(vector.Raw, vector.Canvas)) ==
                            new ImportedEditorTheme(vector.Canonical, vector.Rgb) &&
                        ReadTheme(duplicateJson) == new ImportedEditorTheme(vector.Canonical, vector.DuplicateRgb) &&
                        model.CanImportEditorThemes && model.ImportedEditorThemes.Count < 12 &&
                        model.ImportedEditorThemes.Count(theme => theme.Name == vector.Canonical) == 1,
                        "both actual parsed spellings identify the same existing canonical name with distinct valid canvases");
                    modal = OpenImporter();
                    PasteJson(modal, duplicateJson);
                    Require(string.IsNullOrEmpty(Named<TextBlock>(modal, "ThemeImportStatus")?.Text) &&
                        Named<TextBox>(modal, "ThemeJsonText")?.Text == duplicateJson && modal.IsActive,
                        "exact valid duplicate submission starts with no preexisting importer error");
                    Press(modal, Named<Button>(modal, "AddImportedTheme")!);
                    Wait(() => modal.IsVisible && modal.IsActive &&
                        (Named<TextBlock>(modal, "ThemeImportStatus")?.Text is "无法保存主题，名称可能重复。" or
                            "Could not save the theme. The name may already be in use."),
                        "actual composed equivalent duplicate shows the exact name-in-use save refusal, not parse or file error");
                    Require(observer.ReadSetting(storageKey) == beforeDuplicate && Exact(beforeDuplicate) &&
                        model.ImportedEditorThemes.Select(theme => (theme.Name, theme.CanvasRgb)).SequenceEqual(accepted) &&
                        model.ActiveImportedEditorTheme is null && Canvas(main) == originalCanvas,
                        "equivalent name cannot overwrite the existing original canvas or change the durable revision");
                    modal.Close();
                    Wait(() => !modal.IsVisible && settings.IsActive,
                        "duplicate refusal can dismiss to the owning native Appearance");
                }
                Require(Named<ComboBox>(settings, "ImportedThemeSelector")!.Items.Cast<ImportedEditorTheme>()
                    .Select(theme => (theme.Name, theme.CanvasRgb)).SequenceEqual(accepted) &&
                    observer.ReadSetting(storageKey) is { } final && Exact(final),
                    "both exact normalized frozen names and original distinct canvases are visible and persisted");
                // A different valid name with the last refused color still
                // saves in this exact registry. The two target entries were
                // already checked above; this is an independent write control
                // proving the importer was not just generally unable to save.
                var distinctName = "Independent valid name";
                var distinct = vectors[^1];
                var control = OpenImporter();
                PasteJson(control, Json(distinctName, distinct.DuplicateCanvas));
                Press(control, Named<Button>(control, "AddImportedTheme")!);
                accepted.Add((distinctName, distinct.DuplicateRgb));
                Wait(() => !control.IsVisible && settings.IsActive && observer.ReadSetting(storageKey) is { } raw && Exact(raw),
                    "a distinct valid name with the same previously refused color saves in the exact same registry");
                Require(model.ImportedEditorThemes.Select(theme => (theme.Name, theme.CanvasRgb)).SequenceEqual(accepted) &&
                    model.ActiveImportedEditorTheme is null && Canvas(main) == originalCanvas,
                    "the positive save control preserves both target originals and built-in Apply state");
                Console.WriteLine("Native theme canonical duplicate witness: both exact spellings parse to the same normalized key, actual name-in-use status, independent distinct-name save with refused color.");
                Console.WriteLine("Native theme canonical names accepted: physical decomposed Latin and Japanese imports, composed duplicate refusal, exact two original canvases and unchanged built-in Apply state.");

                bool Exact(string raw)
                {
                    using var document = JsonDocument.Parse(raw);
                    var root = document.RootElement;
                    return root.GetProperty("selectedName").ValueKind == JsonValueKind.Null &&
                        root.GetProperty("themes").EnumerateArray().Select(theme =>
                            (theme.GetProperty("name").GetString(), theme.GetProperty("canvasRgb").GetUInt32()))
                            .SequenceEqual(accepted.Select(theme => ((string?)theme.Name, theme.Canvas)));
                }
                Window OpenImporter()
                {
                    Press(settings, Named<Button>(settings, "ImportEditorThemeButton")!);
                    Window? dialog = null;
                    Wait(() => (dialog = settings.OwnedWindows.SingleOrDefault(owned => owned.IsVisible && owned.IsActive &&
                        owned is ImportedThemeImportWindow)) is not null, "physical Import opens the actual owned dialog");
                    return dialog!;
                }
            }
            finally
            {
                foreach (var owned in settings.OwnedWindows.Where(owned => owned.IsVisible).ToArray()) owned.Close();
                settings.Close(); main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally
        {
            app.RequestedThemeVariant = previousVariant;
            fixture.Delete(recursive: true);
        }
        static ImportedEditorTheme? ReadTheme(string source)
        {
            var parser = typeof(ImportedEditorTheme).GetMethod("TryRead", BindingFlags.Static | BindingFlags.NonPublic)!;
            object?[] arguments = [(ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(source), null];
            return parser.Invoke(null, arguments) is true ? arguments[1] as ImportedEditorTheme : null;
        }
        static string Json(string name, string color) => "{\"name\":\"" + name + "\",\"colors\":{\"editor.background\":\"" + color + "\"}}";
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static T? Named<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
        static void PasteJson(Window window, string source)
        {
            var input = Named<TextBox>(window, "ThemeJsonText")!;
            Pointer(window, input);
            Wait(() => input.IsFocused, "actual native JSON text owns keyboard paste");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Expected isolated Headless clipboard.");
            clipboard.SetTextAsync(source).GetAwaiter().GetResult();
            var modifiers = ClipboardModifier(Key.V);
            window.KeyPress(Key.V, modifiers, PhysicalKey.V, null);
            window.KeyRelease(Key.V, modifiers, PhysicalKey.V, null);
            Wait(() => input.Text == source, "physical paste preserves the exact authored Unicode JSON text");
        }
        static void Press(Window window, Button button) => Pointer(window, button);
        static void Pointer(Window window, Control control)
        {
            window.Activate(); control.BringIntoView();
            Point? target = null;
            Wait(() =>
            {
                if (!window.IsActive || !control.IsEffectivelyEnabled || !control.IsEffectivelyVisible) return false;
                foreach (var y in new[] { .5, .25, .75 })
                foreach (var x in new[] { .5, .25, .75 })
                {
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is not { } point ||
                        point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height) continue;
                    if (window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                    { target = point; return true; }
                }
                return false;
            }, "actual mounted control owns physical user pointer");
            var point = target ?? throw new InvalidOperationException("Expected exact native theme import pointer target.");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Pump(110);
        }
        static void Wait(Func<bool> ready, string description)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), description);
        }
    }
}
