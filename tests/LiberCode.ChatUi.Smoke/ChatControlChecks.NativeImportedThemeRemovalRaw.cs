using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeImportedThemeRemovalRaw()
    {
        const string key = "desktop.appearance.imported-editor-themes";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-imported-theme-remove-raw-");
        var path = Path.Combine(fixture.FullName, "fixture.sqlite");
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        try
        {
            using var store = new SqliteOrchestrationEngine(path);
            using var peer = new SqliteOrchestrationEngine(path);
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
                Wait(() => settings.IsActive && Named<ComboBox>(settings, "ImportedThemeSelector") is not null,
                    "real active Appearance and exact theme selector are mounted");
                var a = new ImportedEditorTheme("Active retained", 0x002b36);
                var b = new ImportedEditorTheme("Inactive removal", 0x203040);
                var add = typeof(SettingsViewModel).GetMethod("TryAddImportedEditorTheme", hidden)!;
                Require(add.Invoke(model, [a]) is true && add.Invoke(model, [b]) is true,
                    "production registry accepts both valid synthetic canvas records");
                model.ChosenImportedEditorTheme = model.ImportedEditorThemes.Single(theme => theme.Name == a.Name);
                Wait(() => Named<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected && selected == a,
                    "actual selector mounts the active candidate before physical Apply");
                Press(settings, "ApplyImportedThemeButton");
                Wait(() => Canvas(main) == Color.FromRgb(0, 0x2b, 0x36) && model.ActiveImportedEditorTheme == a,
                    "physical Apply sets the original exact native canvas");
                model.ChosenImportedEditorTheme = model.ImportedEditorThemes.Single(theme => theme.Name == b.Name);
                Wait(() => Named<ComboBox>(settings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected &&
                    selected == b && ReferenceEquals(selected, model.ChosenImportedEditorTheme) &&
                    Named<Button>(settings, "RemoveImportedThemeButton") is { IsEffectivelyEnabled: true },
                    "actual inactive candidate is selected and physical Remove can be invoked");
                var before = peer.ReadSetting(key)!;
                Require(Snapshot(before, [a, b], a.Name) && Canvas(main) == Color.FromRgb(0, 0x2b, 0x36),
                    "independent SQLite observes both exact records and retained applied canvas");
                var dialog = OpenRemoval();
                Press(dialog, "CancelRemoveImportedTheme");
                Wait(() => !dialog.IsVisible && settings.IsActive, "physical Cancel closes only the actual removal modal");
                Require(peer.ReadSetting(key) == before && Snapshot(before, [a, b], a.Name),
                    "ordinary Cancel leaves the exact raw catalog untouched");
                dialog = OpenRemoval();
                var future = JsonNode.Parse(before)!.AsObject();
                future["themes"]!.AsArray()[0]!.AsObject()["futureMetadata"] = new JsonObject { ["version"] = 2 };
                var futureRaw = future.ToJsonString();
                Require(future["revision"]!.GetValue<Guid>() == JsonNode.Parse(before)!["revision"]!.GetValue<Guid>() &&
                    Snapshot(futureRaw, [a, b], a.Name) && peer.TryTransformSetting(key, raw => raw == before ? futureRaw : null, timeoutSeconds: 1) &&
                    peer.ReadSetting(key) == futureRaw,
                    "independent SQLite owner adds unknown metadata to the untouched active theme at the SAME admitted revision");
                Console.WriteLine("Native theme removal raw preflight: physical inactive Remove and Cancel, exact applied canvas, independent same-revision peer metadata mutation.");
                Press(dialog, "ConfirmRemoveImportedTheme");
                Wait(() => !dialog.IsVisible && settings.IsActive, "physical stale confirmation returns to the actual Appearance owner");
                var afterStale = peer.ReadSetting(key);
                if (afterStale is { } overwritten && overwritten != futureRaw && Snapshot(overwritten, [a], a.Name) &&
                    JsonNode.Parse(overwritten)!["themes"]!.AsArray()[0]!["futureMetadata"] is null)
                    Console.WriteLine("Native theme removal raw old outcome: same-revision stale confirmation removed B and discarded active A metadata.");
                Require(afterStale == futureRaw && Snapshot(futureRaw, [a, b], a.Name) &&
                    model.ImportedEditorThemes.SequenceEqual([a, b]) && model.ActiveImportedEditorTheme == a &&
                    Canvas(main) == Color.FromRgb(0, 0x2b, 0x36),
                    "native theme removal raw red: same-revision unknown metadata must not be overwritten by stale Remove confirmation");
                // Already noncanonical raw must fail capture, not merely the later CAS.
                Press(settings, "RemoveImportedThemeButton");
                Require(!settings.OwnedWindows.Any(owned => owned.IsVisible && owned.Name == "RemoveImportedThemeConfirmation") &&
                    peer.ReadSetting(key) == futureRaw && model.ImportedEditorThemes.SequenceEqual([a, b]),
                    "a fresh physical Remove refuses an already extended raw library without rewriting it");
                Require(peer.TryTransformSetting(key, raw => raw == futureRaw ? before : null, timeoutSeconds: 1),
                    "fixture peer restores its precise prior canonical raw bytes");
                dialog = OpenRemoval();
                Press(dialog, "ConfirmRemoveImportedTheme");
                Wait(() => !dialog.IsVisible && settings.IsActive && model.ImportedEditorThemes.SequenceEqual([a]) &&
                    peer.ReadSetting(key) is { } raw && Snapshot(raw, [a], a.Name),
                    "fresh canonical physical confirmation removes exactly inactive B, not the active A");
                Require(Canvas(main) == Color.FromRgb(0, 0x2b, 0x36) && model.ActiveImportedEditorTheme == a &&
                    JsonNode.Parse(peer.ReadSetting(key)!)!["revision"]!.GetValue<Guid>() != JsonNode.Parse(before)!["revision"]!.GetValue<Guid>(),
                    "independent accepted revision and active canvas remain exact after the intended ordinary removal");
                Console.WriteLine("Native theme removal raw accepted: stale same-revision peer bytes and pre-existing unknown fields preserved; fresh physical removal only inactive target, canvas unchanged.");

                Window OpenRemoval()
                {
                    Press(settings, "RemoveImportedThemeButton");
                    Window? modal = null;
                    Wait(() => (modal = settings.OwnedWindows.SingleOrDefault(owned => owned.IsVisible && owned.IsActive &&
                        owned.Name == "RemoveImportedThemeConfirmation")) is not null,
                        "physical Remove opens the actual active owned confirmation");
                    return modal!;
                }
            }
            finally
            {
                foreach (var modal in settings.OwnedWindows.Where(owned => owned.IsVisible).ToArray()) modal.Close();
                settings.Close(); main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally
        {
            app.RequestedThemeVariant = previousVariant;
            fixture.Delete(recursive: true);
        }

        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static bool Snapshot(string raw, ImportedEditorTheme[] expected, string selected)
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            return root.GetProperty("selectedName").GetString() == selected &&
                root.GetProperty("themes").EnumerateArray().Select(theme =>
                    (theme.GetProperty("name").GetString(), theme.GetProperty("canvasRgb").GetUInt32())).SequenceEqual(
                    expected.Select(theme => ((string?)theme.Name, theme.CanvasRgb)));
        }
        static T? Named<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
        static void Press(Window window, string name)
        {
            var button = Named<Button>(window, name)!;
            window.Activate(); button.BringIntoView();
            Point? target = null;
            Wait(() =>
            {
                if (!window.IsActive || !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) return false;
                foreach (var y in new[] { .5, .25, .75 })
                foreach (var x in new[] { .5, .25, .75 })
                {
                    if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is not { } point ||
                        point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height) continue;
                    if (window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)))
                    { target = point; return true; }
                }
                return false;
            }, $"actual native {name} button owns an interior pointer target");
            var point = target ?? throw new InvalidOperationException("Expected exact theme removal pointer target.");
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
