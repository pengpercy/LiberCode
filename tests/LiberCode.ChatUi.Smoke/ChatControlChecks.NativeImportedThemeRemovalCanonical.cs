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
    internal static void NativeImportedThemeRemovalCanonical()
    {
        const string key = "desktop.appearance.imported-editor-themes";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-theme-remove-canonical-");
        var path = Path.Combine(fixture.FullName, "theme.sqlite");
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
            SettingsWindow? settings = null;
            main.Show();
            try
            {
                var retained = new ImportedEditorTheme("Retained canvas", 0x203040);
                var removed = new ImportedEditorTheme("Reset canvas", 0x002b36);
                var add = typeof(SettingsViewModel).GetMethod("TryAddImportedEditorTheme", hidden)!;
                Require(add.Invoke(model, [retained]) is true && add.Invoke(model, [removed]) is true,
                    "production registry admits both exact synthetic ordinary canvas themes");
                model.ChosenImportedEditorTheme = model.ImportedEditorThemes.Single(theme => theme == removed);
                model.ApplyImportedEditorThemeCommand.Execute(null);
                WaitFor(() => model.ActiveImportedEditorTheme == removed && Canvas(main) == Color.FromRgb(0, 0x2b, 0x36),
                    "the exact original imported canvas is actually applied");
                var appliedSettings = OpenSettings();
                settings = appliedSettings;
                WaitFor(() => Named<ComboBox>(appliedSettings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected &&
                    selected == removed && Named<Button>(appliedSettings, "RemoveImportedThemeButton") is { IsEffectivelyEnabled: false },
                    "the actual applied theme cannot be removed by the mounted action");
                appliedSettings.Close();
                settings = null;

                // The real unmounted reset creates fresh registry objects,
                // but the generated chosen property retains an equal old record.
                model.ResetImportedEditorThemeCommand.Execute(null);
                var canonical = model.ImportedEditorThemes.Single(theme => theme == removed);
                Require(model.ChosenImportedEditorTheme == canonical && !ReferenceEquals(model.ChosenImportedEditorTheme, canonical) &&
                    model.ActiveImportedEditorTheme is null && Snapshot(observer.ReadSetting(key)!, [retained, removed], null),
                    "unmounted reset retires the applied theme and preserves the value-equal noncanonical chosen object");
                WaitFor(() => Canvas(main) is { } color && color != Color.FromRgb(0, 0x2b, 0x36),
                    "real reset restores the built-in canvas");
                var builtIn = Canvas(main) ?? throw new InvalidOperationException("Missing actual built-in canvas.");
                var currentSettings = OpenSettings();
                settings = currentSettings;
                WaitFor(() => Named<ComboBox>(currentSettings, "ImportedThemeSelector")?.SelectedItem is ImportedEditorTheme selected &&
                    selected == canonical && ReferenceEquals(selected, canonical) &&
                    Named<Button>(currentSettings, "RemoveImportedThemeButton") is { IsEffectivelyEnabled: true },
                    "reopened actual selector owns the current canonical inactive row and Remove is enabled");
                Require(model.ChosenImportedEditorTheme == canonical && !ReferenceEquals(model.ChosenImportedEditorTheme, canonical) &&
                    model.ActiveImportedEditorTheme is null && Canvas(main) == builtIn,
                    "native reopened selector and chosen value are equal but distinct actual objects");
                var before = observer.ReadSetting(key)!;
                Require(Snapshot(before, [retained, removed], null), "independent SQLite confirms both exact records and no active imported theme");
                Console.WriteLine("Native theme canonical removal preflight: unmounted Reset, exact value-equal distinct chosen and selector, real reopened inactive row enabled, original raw registry.");

                Press(currentSettings, "RemoveImportedThemeButton");
                if (!currentSettings.OwnedWindows.Any(owned => owned.IsVisible && owned.Name == "RemoveImportedThemeConfirmation") &&
                    observer.ReadSetting(key) == before)
                    Console.WriteLine("Native theme canonical removal old outcome: enabled physical Remove opens no owned dialog for value-equal distinct choice.");
                var dialog = RequireRemoval(currentSettings, "native theme canonical removal red: physical Remove must open exact inactive canonical theme confirmation after reset and reopen");
                Require(dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == removed.Name),
                    "real confirmation displays the exact admitted inactive canonical target");
                Press(dialog, "CancelRemoveImportedTheme");
                WaitFor(() => !dialog.IsVisible && currentSettings.IsActive, "physical Cancel returns to the same real settings owner");
                Require(observer.ReadSetting(key) == before && Canvas(main) == builtIn && model.ImportedEditorThemes.SequenceEqual([retained, removed]),
                    "cancel never changes raw catalog or built-in canvas");

                Press(currentSettings, "RemoveImportedThemeButton");
                dialog = RequireRemoval(currentSettings, "fresh canonical Remove opens again");
                var future = JsonNode.Parse(before)!.AsObject();
                future["themes"]!.AsArray()[0]!.AsObject()["futureMetadata"] = new JsonObject { ["version"] = 2 };
                var futureRaw = future.ToJsonString();
                Require(Revision(futureRaw) == Revision(before) && Snapshot(futureRaw, [retained, removed], null) &&
                    observer.TryTransformSetting(key, raw => raw == before ? futureRaw : null, timeoutSeconds: 1),
                    "fixture peer writes unknown metadata to the retained record at same revision while exact dialog is open");
                Press(dialog, "ConfirmRemoveImportedTheme");
                WaitFor(() => !dialog.IsVisible && currentSettings.IsActive, "physical stale confirmation closes without replacing peer bytes");
                Require(observer.ReadSetting(key) == futureRaw && model.ImportedEditorThemes.SequenceEqual([retained, removed]) &&
                    Canvas(main) == builtIn, "value-canonical display never weakens exact raw CAS ownership");
                Press(currentSettings, "RemoveImportedThemeButton");
                Require(!currentSettings.OwnedWindows.Any(owned => owned.IsVisible && owned.Name == "RemoveImportedThemeConfirmation") &&
                    observer.ReadSetting(key) == futureRaw, "fresh capture rejects already extended unknown raw fields");
                Require(observer.TryTransformSetting(key, raw => raw == futureRaw ? before : null, timeoutSeconds: 1),
                    "fixture restores only its own exact canonical raw value");
                Press(currentSettings, "RemoveImportedThemeButton");
                dialog = RequireRemoval(currentSettings, "fresh unchanged raw canonical confirmation is admitted");
                Press(dialog, "ConfirmRemoveImportedTheme");
                WaitFor(() => !dialog.IsVisible && currentSettings.IsActive && model.ImportedEditorThemes.SequenceEqual([retained]) &&
                    observer.ReadSetting(key) is { } after && Snapshot(after, [retained], null),
                    "physical confirmation removes exactly the inactive target and retains the peer");
                Require(model.ActiveImportedEditorTheme is null && Canvas(main) == builtIn &&
                    Revision(observer.ReadSetting(key)!) != Revision(before),
                    "one accepted mutation changes only the intended target and revision; built-in canvas retained");
                Console.WriteLine("Native theme canonical removal accepted: actual inactive value-canonical confirmation, cancel, exact same-revision raw refusal and fresh target-only removal; active guard and built-in canvas intact.");

                SettingsWindow OpenSettings()
                {
                    model.OpenPage("Appearance");
                    var owner = new SettingsWindow { DataContext = model, Width = 1050, Height = 760 };
                    owner.Show(main); owner.Activate();
                    WaitFor(() => owner.IsActive && Named<ComboBox>(owner, "ImportedThemeSelector") is not null,
                        "actual settings window owns mounted Appearance");
                    return owner;
                }
            }
            finally
            {
                if (settings is not null)
                {
                    foreach (var modal in settings.OwnedWindows.Where(owned => owned.IsVisible).ToArray()) modal.Close();
                    settings.Close();
                }
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally
        {
            app.RequestedThemeVariant = previousVariant;
            fixture.Delete(recursive: true);
        }

        static Guid Revision(string raw) => JsonNode.Parse(raw)!["revision"]!.GetValue<Guid>();
        static bool Snapshot(string raw, ImportedEditorTheme[] expected, string? selected)
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            return root.GetProperty("selectedName").GetString() == selected &&
                root.GetProperty("themes").EnumerateArray().Select(theme =>
                    (theme.GetProperty("name").GetString(), theme.GetProperty("canvasRgb").GetUInt32())).SequenceEqual(
                    expected.Select(theme => ((string?)theme.Name, theme.CanvasRgb)));
        }
        static Color? Canvas(MainWindow window) => (window.Background as ISolidColorBrush)?.Color;
        static T? Named<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.IsEffectivelyVisible && control.Name == name);
        static Window RequireRemoval(SettingsWindow settings, string message)
        {
            Window? modal = null;
            WaitFor(() => (modal = settings.OwnedWindows.SingleOrDefault(owned => owned.IsVisible && owned.IsActive &&
                owned.Name == "RemoveImportedThemeConfirmation")) is not null, message);
            return modal!;
        }
        static void Press(Window window, string name)
        {
            var button = Named<Button>(window, name)!;
            window.Activate(); button.BringIntoView();
            Point? target = null;
            WaitFor(() =>
            {
                if (!window.IsActive || !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) return false;
                foreach (var y in new[] { .5, .25, .75 })
                foreach (var x in new[] { .5, .25, .75 })
                {
                    if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is not { } point ||
                        point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height) continue;
                    if (window.InputHitTest(point) is Visual visual && (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                    { target = point; return true; }
                }
                return false;
            }, $"actual native {name} owns an interior pointer target");
            var point = target ?? throw new InvalidOperationException("Expected actual pointer target.");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(110);
        }
    }
}
