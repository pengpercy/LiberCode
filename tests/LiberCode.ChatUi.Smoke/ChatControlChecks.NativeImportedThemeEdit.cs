using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeImportedThemeEdit()
    {
        const string key = "desktop.appearance.imported-editor-themes";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-imported-theme-edit-");
        var path = Path.Combine(fixture.FullName, "theme.sqlite");
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        try
        {
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var workspace = new MainWindowViewModel(store);
            var model = workspace.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model, null);
            var main = new MainWindow { DataContext = workspace, Width = 1080, Height = 720 };
            SettingsWindow? settings = null;
            main.Show();
            try
            {
                var a = new ImportedEditorTheme("Night one", 0x002b36);
                var b = new ImportedEditorTheme("Spare two", 0x203040);
                var add = typeof(SettingsViewModel).GetMethod("TryAddImportedEditorTheme", hidden)!;
                Require(add.Invoke(model, [a]) is true && add.Invoke(model, [b]) is true,
                    "the ordinary persistent registry adds exactly two validated synthetic fixtures");
                model.ChosenImportedEditorTheme = model.ImportedEditorThemes.Single(theme => theme.Name == a.Name);
                model.ApplyImportedEditorThemeCommand.Execute(null);
                WaitFor(() => Canvas(main) == Color.FromRgb(0, 0x2b, 0x36),
                    "the actual MainWindow has the chosen imported canvas");
                settings = OpenSettings();
                WaitFor(() => Selector(settings!).SelectedItem is ImportedEditorTheme { Name: "Night one" },
                    "actual mounted Appearance owns the applied catalog selection");
                settings.Close();
                settings = null;
                // With no Selector binding mounted, Reset / Apply deserialize
                // fresh registry entries, while the generated property setter
                // retains the old value-equal chosen object.
                model.ResetImportedEditorThemeCommand.Execute(null);
                model.ApplyImportedEditorThemeCommand.Execute(null);
                var chosen = model.ChosenImportedEditorTheme;
                var canonical = model.ImportedEditorThemes.Single(theme => theme.Name == a.Name);
                Require(chosen == canonical && !ReferenceEquals(chosen, canonical) &&
                    model.ActiveImportedEditorTheme == a && Snapshot(store.ReadSetting(key)!, a, b, a.Name),
                    "real unmounted Reset / Apply preserve the selected value but produce distinct registry ownership");
                settings = OpenSettings();
                WaitFor(() => Selector(settings!).SelectedItem is ImportedEditorTheme selected && selected == a &&
                    Canvas(main) == Color.FromRgb(0, 0x2b, 0x36), "reopened Appearance and main canvas are actually mounted on the exact theme");
                Require(model.ChosenImportedEditorTheme == canonical &&
                    !ReferenceEquals(model.ChosenImportedEditorTheme, canonical),
                    "mounted choice still holds the value-equal noncanonical record rather than silently repairing ownership");
                Console.WriteLine("Imported-theme edit preflight: SQLite, unmounted value-canonical choice and real reopened native Appearance.");
                Require(ControlNamed<Button>(settings, "EditImportedThemeButton") is { IsEffectivelyEnabled: true },
                    "imported-theme-edit-old-red: a persisted imported theme requires an enabled native Edit action after value-equal rebind");

                var before = store.ReadSetting(key)!;
                var dialog = OpenEdit(settings);
                Require(ControlNamed<TextBox>(dialog, "EditImportedThemeName")?.Text == a.Name &&
                    ControlNamed<TextBox>(dialog, "EditImportedThemeCanvas")?.Text == "#002B36",
                    "physical Edit uses the exact canonical persisted name and canvas");
                var unchangedCatalog = model.ImportedEditorThemes;
                Fill(dialog, "EditImportedThemeName", "  Night one  ");
                Fill(dialog, "EditImportedThemeCanvas", "#002b36");
                Click(dialog, "SaveEditedImportedTheme");
                WaitFor(() => !dialog.IsVisible && settings!.IsActive, "semantically unchanged validated Save closes the real owned dialog");
                using (var unchangedPeer = new SqliteOrchestrationEngine(path))
                {
                    var unchangedRaw = unchangedPeer.ReadSetting(key)!;
                    Require(unchangedRaw == before && Revision(unchangedRaw) == Revision(before) &&
                        ReferenceEquals(model.ImportedEditorThemes, unchangedCatalog) &&
                        model.ActiveImportedEditorTheme == a && Canvas(main) == Color.FromRgb(0, 0x2b, 0x36),
                        "semantic no-op Save preserves exact raw bytes, revision, registry reference and actual canvas");
                }
                Console.WriteLine("Native imported-theme no-op: physical normalized unchanged Save closes without raw, revision, registry or canvas change.");

                dialog = OpenEdit(settings);
                Fill(dialog, "EditImportedThemeName", "SPARE TWO");
                Click(dialog, "SaveEditedImportedTheme");
                Require(dialog.IsVisible && store.ReadSetting(key) == before &&
                    !string.IsNullOrEmpty(ControlNamed<TextBlock>(dialog, "EditImportedThemeStatus")?.Text),
                    "case-insensitive duplicate refuses the actual save without writing");
                Fill(dialog, "EditImportedThemeName", "Renamed night");
                Fill(dialog, "EditImportedThemeCanvas", "#abcdef");
                Click(dialog, "CancelEditImportedTheme");
                WaitFor(() => !dialog.IsVisible && settings!.IsActive, "actual Cancel returns to the owning Appearance");
                Require(store.ReadSetting(key) == before && Canvas(main) == Color.FromRgb(0, 0x2b, 0x36),
                    "Cancel does not change bytes or canvas");

                dialog = OpenEdit(settings);
                Fill(dialog, "EditImportedThemeName", "Renamed night");
                Fill(dialog, "EditImportedThemeCanvas", "#abcdef");
                Click(dialog, "SaveEditedImportedTheme");
                var renamed = new ImportedEditorTheme("Renamed night", 0xabcdef);
                WaitFor(() => !dialog.IsVisible && settings!.IsActive && Canvas(main) == Color.FromRgb(0xab, 0xcd, 0xef) &&
                    Snapshot(store.ReadSetting(key)!, renamed, b, renamed.Name), "real save changes precisely the active record and selected name/canvas");
                using var peer = new SqliteOrchestrationEngine(path);
                var accepted = store.ReadSetting(key)!;
                Require(peer.ReadSetting(key) == accepted && Revision(accepted) != Revision(before),
                    "independent fresh SQLite owner sees the exact accepted new revision");

                dialog = OpenEdit(settings);
                // Equal visible values but changed exact raw revision from
                // another genuine local database owner: old dialog must lose.
                var peerNode = JsonNode.Parse(accepted)!.AsObject();
                peerNode["revision"] = JsonValue.Create(Guid.NewGuid());
                var peerPayload = peerNode.ToJsonString();
                Require(peer.TryTransformSetting(key, value => value == accepted ? peerPayload : null, timeoutSeconds: 1),
                    "peer actually commits a replacement revision");
                Click(dialog, "SaveEditedImportedTheme");
                Require(dialog.IsVisible && peer.ReadSetting(key) == peerPayload &&
                    Canvas(main) == Color.FromRgb(0xab, 0xcd, 0xef) &&
                    !string.IsNullOrEmpty(ControlNamed<TextBlock>(dialog, "EditImportedThemeStatus")?.Text),
                    "semantically unchanged Save with a retired raw revision is not admitted as a no-op");
                Fill(dialog, "EditImportedThemeCanvas", "#010203");
                Click(dialog, "SaveEditedImportedTheme");
                Require(dialog.IsVisible && peer.ReadSetting(key) == peerPayload &&
                    Canvas(main) == Color.FromRgb(0xab, 0xcd, 0xef), "stale physical save cannot overwrite the peer or change the canvas");
                Click(dialog, "CancelEditImportedTheme");
                WaitFor(() => !dialog.IsVisible && settings!.IsActive, "stale dialog can still be canceled");

                settings.Close();
                settings = null;
                // Refresh model through normal accepted operations with the
                // current registry, then open another edit and exercise ABA.
                model.ResetImportedEditorThemeCommand.Execute(null);
                model.ApplyImportedEditorThemeCommand.Execute(null);
                settings = OpenSettings();
                dialog = OpenEdit(settings);
                model.ChosenImportedEditorTheme = model.ImportedEditorThemes.Single(theme => theme.Name == b.Name);
                model.ChosenImportedEditorTheme = model.ImportedEditorThemes.Single(theme => theme.Name == renamed.Name);
                Pump(100);
                var beforeAba = store.ReadSetting(key)!;
                Fill(dialog, "EditImportedThemeName", "Must not write");
                Click(dialog, "SaveEditedImportedTheme");
                WaitFor(() => !dialog.IsVisible && settings!.IsActive, "retired choice's dialog refuses and dismisses");
                Require(store.ReadSetting(key) == beforeAba && Snapshot(beforeAba, renamed, b, renamed.Name),
                    "choice ABA cannot regain edit authority");
                var extended = JsonNode.Parse(beforeAba)!.AsObject();
                extended["futureMetadata"] = "preserve";
                var extendedRaw = extended.ToJsonString();
                Require(peer.TryTransformSetting(key, raw => raw == beforeAba ? extendedRaw : null, timeoutSeconds: 1),
                    "peer commits an unknown field without changing the visible choice");
                Click(settings, "EditImportedThemeButton");
                Require(!settings.OwnedWindows.Any(window => window.IsVisible && window.Name == "EditImportedThemeDialog") &&
                    peer.ReadSetting(key) == extendedRaw, "unknown metadata prevents capture and remains byte-exact");
                Require(peer.TryTransformSetting(key, raw => raw == extendedRaw ? beforeAba : null, timeoutSeconds: 1),
                    "fixture peer restores its exact prior raw registry");
            }
            finally
            {
                if (settings is not null)
                {
                    foreach (var modal in settings.OwnedWindows.Where(window => window.IsVisible).ToArray()) modal.Close();
                    settings.Close();
                }
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
            using var cold = new SqliteOrchestrationEngine(path);
            var coldRaw = cold.ReadSetting(key)!;
            Require(Snapshot(coldRaw, new("Renamed night", 0xabcdef), new("Spare two", 0x203040), "Renamed night"),
                "cold SQLite preserves only the two expected records and selected name");

            SettingsWindow OpenSettings()
            {
                model.OpenPage("Appearance");
                var window = new SettingsWindow { DataContext = model, Width = 1050, Height = 760 };
                window.Show(main);
                window.Activate();
                WaitFor(() => window.IsActive && ControlNamed<ComboBox>(window, "ImportedThemeSelector") is not null,
                    "actual Appearance controls are mounted and active");
                return window;
            }
        }
        finally
        {
            app.RequestedThemeVariant = previousVariant;
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("Native imported-theme editing: full-value rebound canonical owner, real edit/cancel, duplicate, peer raw CAS and choice ABA.");

        static Guid Revision(string raw) => JsonNode.Parse(raw)!["revision"]!.GetValue<Guid>();
        static bool Snapshot(string raw, ImportedEditorTheme a, ImportedEditorTheme b, string? selected)
        {
            using var json = JsonDocument.Parse(raw);
            var root = json.RootElement;
            return root.GetProperty("selectedName").GetString() == selected &&
                root.GetProperty("themes").EnumerateArray().Select(theme =>
                    (theme.GetProperty("name").GetString(), theme.GetProperty("canvasRgb").GetUInt32()))
                    .SequenceEqual([(a.Name, a.CanvasRgb), (b.Name, b.CanvasRgb)]);
        }
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static T? ControlNamed<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().SingleOrDefault(item => item.Name == name && item.IsEffectivelyVisible);
        static ComboBox Selector(Window window) => ControlNamed<ComboBox>(window, "ImportedThemeSelector")!;
        static Window OpenEdit(SettingsWindow settings)
        {
            Click(settings, "EditImportedThemeButton");
            Window? dialog = null;
            WaitFor(() => (dialog = settings.OwnedWindows.SingleOrDefault(window => window.IsVisible &&
                window.IsActive && window.Name == "EditImportedThemeDialog")) is not null,
                "physical Edit opens the real owned native dialog");
            WaitFor(() => dialog!.FocusManager?.GetFocusedElement() is Visual focused &&
                ReferenceEquals(TopLevel.GetTopLevel(focused), dialog),
                "the real owned modal receives native focus without moving focus from another dialog control");
            return dialog!;
        }
        static void Fill(Window window, string name, string value)
        {
            var box = ControlNamed<TextBox>(window, name)!;
            var point = Center(box, window);
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            WaitFor(() => box.IsFocused, "physical edit field owns focus");
            var select = ClipboardModifier(Key.V);
            window.KeyPress(Key.A, select, PhysicalKey.A, null);
            window.KeyRelease(Key.A, select, PhysicalKey.A, null);
            window.Clipboard!.SetTextAsync(value).GetAwaiter().GetResult();
            var paste = ClipboardModifier(Key.V);
            window.KeyPress(Key.V, paste, PhysicalKey.V, null);
            window.KeyRelease(Key.V, paste, PhysicalKey.V, null);
            WaitFor(() => box.Text == value, "native field received the exact literal paste");
        }
        static void Click(Window window, string name)
        {
            var button = ControlNamed<Button>(window, name)!;
            window.Activate();
            button.BringIntoView();
            Point? target = null;
            WaitFor(() =>
            {
                if (!window.IsActive || !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) return false;
                foreach (var y in new[] { .5, .25, .75 })
                foreach (var x in new[] { .5, .25, .75 })
                {
                    if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is not { } point ||
                        point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height)
                        continue;
                    if (window.InputHitTest(point) is Visual visual && (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                    {
                        target = point;
                        return true;
                    }
                }
                return false;
            }, $"actual native button {name} owns an interior pointer target");
            var pointerTarget = target ?? throw new InvalidOperationException("Native theme button pointer target unavailable.");
            window.MouseMove(pointerTarget);
            window.MouseDown(pointerTarget, MouseButton.Left);
            window.MouseUp(pointerTarget, MouseButton.Left);
            Pump(110);
        }
    }
}
