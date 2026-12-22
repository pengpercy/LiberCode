using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInterfaceFont()
    {
        const string key = "appearance.interface-font";
        var directory = Directory.CreateTempSubdirectory("libercode-interface-font-");
        try
        {
            var file = Path.Combine(directory.FullName, "desktop.db");
            using var database = new SqliteOrchestrationEngine(file);
            database.WriteSetting("providers.enableUpdateChecks", "false");
            var missing = CacheUnavailableInterfaceFont();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var workspace = Workspace(database);
            var main = new MainWindow { DataContext = workspace, Width = 1140, Height = 800 };
            var settings = new SettingsWindow { DataContext = workspace.Settings, Width = 900, Height = 775 };
            var code = new TextBlock { Text = "code", Opacity = 0, IsHitTestVisible = false };
            code.Classes.Add("mono");
            ((Grid)settings.Content!).Children.Add(code);
            main.Show();
            settings.Show();
            try
            {
                Pump(180);
                Click(settings, settings.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("navRow") && b.DataContext is SettingsPage { Name: "Appearance" }));
                Pump(250);
                Require(settings.GetVisualDescendants().OfType<Button>().Any(b =>
                    b.IsEffectivelyVisible && b.DataContext is SettingRowViewModel { Name: "主题" }), "Appearance is mounted.");
                var input = settings.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Name == "InterfaceFontInput")
                    ?? throw new InvalidOperationException("Appearance is mounted but has no interface font editor.");
                var originalMain = main.FontFamily;
                var originalSettings = settings.FontFamily;
                var originalCode = code.FontFamily;
                var originalTerminal = TerminalFont();
                var theme = observer.ReadSetting("theme");
                Require(AutomationProperties.GetName(input) is "Interface font family" or "界面字体" &&
                    string.IsNullOrEmpty(input.Text) && Reset() is null && observer.ReadSetting(key) is null,
                    "default face needs no override or database write");
                var families = FontManager.Current.SystemFonts.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(x => x.Length is > 0 and <= 128 && x.IndexOfAny([':', '#', ',', '/', '\\']) < 0)
                    .OrderBy(x => x switch { "DejaVu Serif" => 0, "DejaVu Sans" => 1, _ => 2 }).Take(2).ToArray();
                Require(families.Length == 2, "fixture requires two installed system font families");
                var first = families[0];
                var second = families[1];
                using var probe = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
                probe.Open();
                using var command = probe.CreateCommand();
                command.CommandText = """
                    CREATE TABLE font_writes (value TEXT);
                    CREATE TRIGGER count_font_writes BEFORE INSERT ON app_settings
                    WHEN NEW.key = 'appearance.interface-font'
                    BEGIN INSERT INTO font_writes VALUES (NEW.value); END;
                    """;
                command.ExecuteNonQuery();
                command.CommandText = "SELECT COUNT(*) FROM font_writes;";
                long priorScenarioWrites = 0;
                long Writes() => (long)command.ExecuteScalar()! - priorScenarioWrites;

                // Frozen T3 4ef70dd604658fcd: preserve its exact typed drafts and
                // native Enter, debounce, Escape and Tab behavior. The alias
                // persists as an alias but resolves to a real local fixed face.
                Fill("   ");
                KeyStroke(Key.Enter, PhysicalKey.Enter);
                Require(input.Text == "" && Reset() is null && observer.ReadSetting(key) is null && Writes() == 0,
                    "blank input clears without saving a default or applying an override");
                Fill("  monospace  ");
                KeyStroke(Key.Enter, PhysicalKey.Enter);
                var actualMonospace = main.FontFamily;
                Require(input.Text == "monospace" && AppliedMonospace(actualMonospace) && Writes() == 1 &&
                    !HasError() && Reset() is not null,
                    "native interface-font alias red: padded monospace Enter persists the canonical alias and renders a real fixed-pitch face");
                input.SelectionStart = input.SelectionEnd = input.CaretIndex = "monospace".Length;
                settings.KeyTextInput(" ");
                Pump(40);
                RunTimerLoop();
                Require(input.IsFocused && input.Text == "monospace " && input.CaretIndex == "monospace ".Length &&
                    AppliedMonospace(actualMonospace) && Writes() == 1,
                    "the real save timer preserves trailing space and caret without rewriting the same alias");
                settings.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(80);
                Require(settings.IsVisible, "native interface-font Escape red: focused font input does not close Settings");
                settings.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Require(settings.IsVisible && input.IsFocused && input.Text == "monospace " &&
                    input.CaretIndex == "monospace ".Length && !HasError() && AppliedMonospace(actualMonospace) && Writes() == 1,
                    "Escape from the focused font editor leaves the Settings window, draft and applied face intact");
                KeyStroke(Key.Tab, PhysicalKey.Tab);
                Require(!input.IsFocused && input.Text == "monospace" && AppliedMonospace(actualMonospace) && Writes() == 1,
                    "Tab normalizes the alias without writing again");
                const string unknownFont = "  NoSuchFont  ";
                Fill(unknownFont);
                KeyStroke(Key.Tab, PhysicalKey.Tab);
                Require(!input.IsFocused && input.Text == unknownFont && HasError() &&
                    AppliedMonospace(actualMonospace) && Writes() == 1,
                    "the exact unavailable name stays untrimmed, reports an error and never replaces the saved alias");
                var clearAlias = Reset()!;
                clearAlias.BringIntoView();
                Pump(120);
                Click(settings, clearAlias);
                Require(Writes() == 2 && Reset() is null && input.Text == "" && !HasError() && observer.ReadSetting(key) == "" &&
                    main.FontFamily.Equals(originalMain) && settings.FontFamily.Equals(originalSettings),
                    "reset returns both windows to their independent original faces before the installed-name scenario");
                priorScenarioWrites += Writes();

                Fill("   ");
                KeyStroke(Key.Enter, PhysicalKey.Enter);
                Require(input.Text == "" && Reset() is null && Writes() == 0, "blank input trims without saving a default");
                Fill($"  {first}  ");
                KeyStroke(Key.Enter, PhysicalKey.Enter);
                Require(input.Text == first && Applied(first) && Writes() == 1 && Reset() is not null,
                    "Enter applies a trimmed installed face to both windows and persists once");
                input.SelectionStart = input.SelectionEnd = input.CaretIndex = first.Length;
                settings.KeyTextInput(" ");
                Pump(40);
                RunTimerLoop();
                Require(input.IsFocused && input.Text == first + " " && input.CaretIndex == first.Length + 1 &&
                    Writes() == 1 && Applied(first), "debouncing identical input keeps the trailing space and caret without a write");
                KeyStroke(Key.Tab, PhysicalKey.Tab);
                Require(!input.IsFocused && input.Text == first && Writes() == 1, "Tab finishes the edit without rewriting");

                foreach (var invalid in new[] { "  NoSuchFont-4ef70dd604658fcd  ", "avares://LiberCode/Assets#Inter" })
                {
                    Fill(invalid);
                    KeyStroke(Key.Tab, PhysicalKey.Tab);
                    Require(!input.IsFocused && input.Text == invalid && HasError() && Applied(first) && Writes() == 1,
                        "unknown names and resource URIs keep the draft, feedback, previous face and saved value");
                }

                if (missing is not null)
                {
                    Fill(missing);
                    KeyStroke(Key.Enter, PhysicalKey.Enter);
                    Require(input.Text == missing && HasError() && Applied(first) && Writes() == 1,
                        "a cached unavailable font cannot replace a working interface face or its saved value");
                }

                Fill("  " + second + " ");
                RunTimerLoop();
                Require(input.IsFocused && input.Text == "  " + second + " " && !HasError() && Applied(second) && Writes() == 2,
                    "real dispatcher timer saves a changed face without rewriting the editor");
                KeyStroke(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == second && Writes() == 2, "the saved draft normalizes only on blur");
                var reopened = Workspace(observer);
                try
                {
                    var restored = new MainWindow { DataContext = reopened };
                    try
                    {
                        restored.Show();
                        Pump(100);
                        Require(restored.FontFamily.Name == second && Writes() == 2, "a fresh window restores the saved face without rewriting it");
                    }
                    finally { restored.Close(); }
                }
                finally { Close(reopened); }

                settings.Activate();
                var reset = Reset()!;
                reset.BringIntoView();
                Pump(120);
                Click(settings, reset);
                Require(Reset() is null && input.Text == "" && observer.ReadSetting(key) == "" && Writes() == 3 &&
                    main.FontFamily.Equals(originalMain) && settings.FontFamily.Equals(originalSettings) &&
                    observer.ReadSetting("theme") == theme, "reset removes the override and restores the original theme defaults");

                if (missing is not null)
                {
                    // Simulate an older installation persisting the unrenderable fallback.
                    database.WriteSetting(key, missing);
                    var recovery = Workspace(observer);
                    var recovered = new MainWindow { DataContext = recovery };
                    var preferences = new SettingsWindow { DataContext = recovery.Settings, Width = 900, Height = 775 };
                    try
                    {
                        recovered.Show();
                        preferences.Show();
                        Pump(180);
                        Click(preferences, preferences.GetVisualDescendants().OfType<Button>().Single(b =>
                            b.IsEffectivelyVisible && b.Classes.Contains("navRow") && b.DataContext is SettingsPage { Name: "Appearance" }));
                        Pump(250);
                        Require(recovered.FontFamily.Equals(originalMain) && preferences.FontFamily.Equals(originalSettings) &&
                            recovery.Settings.InterfaceFontDraft == missing && recovery.Settings.HasInterfaceFontError &&
                            observer.ReadSetting(key) == missing && Writes() == 4,
                            "reopening with a stale font uses theme defaults and reports it without rewriting the setting");
                        var clear = preferences.GetVisualDescendants().OfType<Button>().Single(b =>
                            b.IsEffectivelyVisible && b.Name == "ResetInterfaceFontButton");
                        clear.BringIntoView();
                        Pump(100);
                        Click(preferences, clear);
                        Require(!recovery.Settings.HasInterfaceFontError && !recovery.Settings.CanResetInterfaceFont &&
                            recovery.Settings.InterfaceFontDraft == "" && observer.ReadSetting(key) == "" && Writes() == 5 &&
                            recovered.FontFamily.Equals(originalMain) && preferences.FontFamily.Equals(originalSettings),
                            "reset explicitly clears the stale record once without disturbing either default face");
                    }
                    finally
                    {
                        preferences.Close();
                        recovered.Close();
                        Close(recovery);
                    }
                }

                Button? Reset() => settings.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(x => x.IsEffectivelyVisible && x.Name == "ResetInterfaceFontButton");
                bool HasError() => settings.GetVisualDescendants().OfType<TextBlock>().Any(b =>
                    b.IsEffectivelyVisible && b.Name == "InterfaceFontError" && !string.IsNullOrWhiteSpace(b.Text));
                bool AppliedMonospace(FontFamily actual) => observer.ReadSetting(key) == "monospace" &&
                    !actual.Equals(originalMain) && main.FontFamily.Equals(actual) && settings.FontFamily.Equals(actual) &&
                    FontManager.Current.SystemFonts.TryGetGlyphTypeface(actual.Name, FontStyle.Normal,
                        FontWeight.Normal, FontStretch.Normal, out var glyph) && glyph.Metrics.IsFixedPitch &&
                    code.FontFamily.Equals(originalCode) && TerminalFont().Equals(originalTerminal) &&
                    main.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.FontFamily.Equals(actual));
                bool Applied(string name) => observer.ReadSetting(key) == name && main.FontFamily.Name == name &&
                    settings.FontFamily.Name == name && code.FontFamily.Equals(originalCode) && TerminalFont().Equals(originalTerminal) &&
                    main.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.FontFamily.Name == name);
                void Fill(string value)
                {
                    input.BringIntoView();
                    input.Focus();
                    Pump(60);
                    input.SelectAll();
                    settings.KeyTextInput(value);
                    Pump(40);
                    Require(input.IsFocused && input.Text == value, "native input accepts the exact untrimmed draft");
                }
                void KeyStroke(Key keyCode, PhysicalKey physical)
                {
                    settings.KeyPress(keyCode, RawInputModifiers.None, physical, null);
                    settings.KeyRelease(keyCode, RawInputModifiers.None, physical, null);
                    Pump(80);
                }
            }
            finally
            {
                settings.Close();
                main.Close();
                Close(workspace);
            }
        }
        finally { directory.Delete(recursive: true); }

        static MainWindowViewModel Workspace(SqliteOrchestrationEngine engine)
        {
            var workspace = new MainWindowViewModel(engine);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace.Settings, null);
            return workspace;
        }
        static FontFamily TerminalFont() => (FontFamily)typeof(TerminalCanvas)
            .GetField("MonoFont", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
    }

    private static string? CacheUnavailableInterfaceFont()
    {
        if (!OperatingSystem.IsLinux()) return null;
        // Exercise the real Avalonia 12.2 negative cache, independent of the installed font set.
        const string missing = "LiberCodeAbsentFaceDFFB";
        var fonts = FontManager.Current.SystemFonts;
        Require(!fonts.TryGetGlyphTypeface(missing, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _) &&
            fonts.Any(f => f.Name == missing), "the failed Linux font lookup must have left a real unrenderable system entry");
        return missing;
    }
}
