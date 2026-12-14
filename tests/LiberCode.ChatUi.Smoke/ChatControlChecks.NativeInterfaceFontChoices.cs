using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInterfaceFontChoices()
    {
        const string key = "appearance.interface-font";
        var directory = Directory.CreateTempSubdirectory("libercode-font-choices-");
        try
        {
            var file = Path.Combine(directory.FullName, "desktop.db");
            using var database = new SqliteOrchestrationEngine(file);
            database.WriteSetting("providers.enableUpdateChecks", "false");
            var missing = CacheUnavailableInterfaceFont();
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var workspace = new MainWindowViewModel(database);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace.Settings, null);
            var main = new MainWindow { DataContext = workspace, Width = 1140, Height = 800 };
            var settings = new SettingsWindow { DataContext = workspace.Settings, Width = 900, Height = 775 };
            main.Show();
            settings.Show();
            try
            {
                Pump(180);
                Click(settings, settings.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("navRow") && b.DataContext is SettingsPage { Name: "Appearance" }));
                Pump(250);
                var input = settings.GetVisualDescendants().OfType<TextBox>().Single(b =>
                    b.IsEffectivelyVisible && b.Name == "InterfaceFontInput");
                var trigger = settings.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Name == "ChooseInterfaceFontButton")
                    ?? throw new InvalidOperationException("Appearance must offer searchable installed interface font choices.");
                var original = main.FontFamily;
                static string[] CandidateNames() => FontManager.Current.SystemFonts.Select(x => x.Name)
                    .Where(x => x.Length is > 0 and <= 128 && !x.Any(char.IsControl) && x.Trim() == x &&
                        x.IndexOfAny([':', '#', ',', '/', '\\']) < 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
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
                long Writes() => (long)command.ExecuteScalar()!;
                trigger.BringIntoView();
                Pump(80);
                var candidates = CandidateNames();
                Click(settings, trigger, 200);
                var menu = (Flyout)trigger.Flyout!;
                var panel = (StackPanel)menu.Content!;
                var search = panel.Children.OfType<TextBox>().Single();
                var list = panel.Children.OfType<ListBox>().Single();
                string[] Rows() => list.Items.Cast<string>().ToArray();
                Require(menu.IsOpen && search.IsFocused, "opening the popup focuses the search field");
                // Run the production picker first. Then derive an independent oracle from the pre-click snapshot.
                var unreadable = new List<string>();
                var fonts = FontManager.Current.SystemFonts;
                string[] Usable(string[] snapshot) => snapshot.Where(name =>
                {
                    try
                    {
                        return fonts.TryGetGlyphTypeface(name, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _);
                    }
                    catch (Exception error) when (error.GetType() == typeof(Exception) &&
                        error.Message == "Unable to read the tables for the file.")
                    {
                        unreadable.Add(name);
                        return false;
                    }
                }).ToArray();
                var families = Usable(candidates);
                var face = families.First(x => x != original.Name && x.Length > 3 &&
                    !families.Any(y => y != x && y.Contains(x, StringComparison.OrdinalIgnoreCase)));
                Require(missing is null || !Rows().Contains(missing),
                    "an unresolved system font cache entry must not be offered for selection");
                Require(Rows().SequenceEqual(families),
                    "the popup offers each usable installed family once in name order");
                Filter("avares://LiberCode/Assets#Inter");
                Require(Rows().Length == 0 && !workspace.Settings.HasInterfaceFontError, "search is not a font resource input");
                Filter(face[1..].ToLowerInvariant());
                Require(Rows().SequenceEqual(families.Where(x => x.Contains(face[1..], StringComparison.OrdinalIgnoreCase))),
                    "substring filtering is case-insensitive");
                Filter(face.ToLowerInvariant());
                RunTimerLoop();
                Require(Rows().SequenceEqual([face]) && Writes() == 0 && observer.ReadSetting(key) is null &&
                    string.IsNullOrEmpty(input.Text) && main.FontFamily.Equals(original),
                    "even a valid exact query past the manual edit delay is read-only");
                settings.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                settings.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Pump(120);
                Require(!menu.IsOpen && settings.IsVisible && Writes() == 0, "Escape dismisses only the choices");
                // Looking up a face can register additional localized names in Avalonia's system collection.
                var nextCandidates = CandidateNames();
                Click(settings, trigger, 200);
                Require(menu.IsOpen, "the same button reopens the font menu");
                Require(search.IsFocused, "reopening focuses the font search");
                Require(string.IsNullOrEmpty(search.Text), "reopening clears the previous query");
                Require(Writes() == 0 && observer.ReadSetting(key) is null && string.IsNullOrEmpty(input.Text) &&
                    main.FontFamily.Equals(original), "reopening leaves the draft and saved font untouched");
                var nextFamilies = Usable(nextCandidates);
                var reopenedRows = Rows();
                Console.WriteLine($"Font picker snapshots: first={families.Length}, next={nextFamilies.Length}, actual={reopenedRows.Length}.");
                Require(!families.Except(reopenedRows, StringComparer.Ordinal).Any(),
                    "reopening retains all initially usable font names");
                Require(missing is null || !reopenedRows.Contains(missing), "reopening excludes cached misses");
                Require(reopenedRows.SequenceEqual(nextFamilies),
                    $"reopening lists exactly the current usable names: first={families.Length}, expected={nextFamilies.Length}, actual={reopenedRows.Length}");
                Filter(face.ToLowerInvariant());
                var choice = list.GetVisualDescendants().OfType<Button>().Single(x =>
                    x.IsEffectivelyVisible && x.Name == "InterfaceFontChoice" && Equals(x.Content, face));
                Click(settings, choice, 180);
                RunTimerLoop();
                Require(!menu.IsOpen && Writes() == 1 && observer.ReadSetting(key) == face && input.Text == face &&
                    main.FontFamily.Name == face && settings.FontFamily.Name == face,
                    "choosing a row commits the canonical face once through the existing editor");

                main.Activate();
                workspace.OpenCommandPaletteCommand.Execute(null);
                Pump(220);
                var palette = main.OwnedWindows.Single(w => w.IsVisible &&
                    w.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"));
                try
                {
                    Require(palette.FontFamily.Name == face && palette.GetVisualDescendants().OfType<TextBlock>()
                        .Any(x => x.IsEffectivelyVisible && x.FontFamily.Name == face),
                        "the real owned command palette inherits the interface face");
                    settings.Activate();
                    var reset = settings.GetVisualDescendants().OfType<Button>().Single(x =>
                        x.IsEffectivelyVisible && x.Name == "ResetInterfaceFontButton");
                    reset.BringIntoView();
                    Pump(80);
                    Click(settings, reset);
                    Require(palette.IsVisible && palette.FontFamily.Equals(original) && main.FontFamily.Equals(original) &&
                        Writes() == 2 && observer.ReadSetting(key) == "", "an already open owned window follows reset");
                }
                finally { palette.Close(); }

                settings.Activate();
                Pump(100);
                Click(settings, trigger, 200);
                Filter(face.ToLowerInvariant());
                settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                settings.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(120);
                Require(!menu.IsOpen && Writes() == 3 && input.Text == face && observer.ReadSetting(key) == face,
                    "explicit Enter applies a matching installed family through the same route");

                main.Activate();
                workspace.OpenCommandPaletteCommand.Execute(null);
                Pump(220);
                var reopened = main.OwnedWindows.Single(w => w.IsVisible &&
                    w.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"));
                try
                {
                    Require(!ReferenceEquals(palette, reopened) && reopened.FontFamily.Name == face,
                        "a newly opened command palette binds independently after the first one closes");
                }
                finally { reopened.Close(); }
                Pump(80);

                var dialog = new Window { Width = 320, Height = 180, FontFamily = original };
                try
                {
                    dialog.Show(main);
                    Pump(80);
                    Require(dialog.FontFamily.Equals(original), "an explicit local face outranks the owner");
                    dialog.ClearValue(Window.FontFamilyProperty);
                    Pump(80);
                    Require(dialog.FontFamily.Name == face, "clearing a local override reveals the current inherited face");
                    dialog.Hide();
                    dialog.Show(settings);
                    Pump(80);
                    Require(dialog.FontFamily.Name == face && ReferenceEquals(dialog.Owner, settings),
                        "a hidden window can be shown again under Settings");
                    dialog.Hide();
                    dialog.Show();
                    Pump(80);
                    Require(dialog.Owner is null && dialog.FontFamily.Equals(original) && Writes() == 3,
                        "an unowned window does not retain the previous owner's font or write settings");
                }
                finally { dialog.Close(); }

                if (unreadable.Count > 0)
                {
                    settings.Activate();
                    input.BringIntoView();
                    input.Focus();
                    Pump(60);
                    input.SelectAll();
                    settings.KeyTextInput(unreadable[0]);
                    Pump(40);
                    Require(input.IsFocused && input.Text == unreadable[0], "the manual field receives the unreadable family");
                    settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    settings.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(100);
                    Require(input.Text == unreadable[0] && workspace.Settings.HasInterfaceFontError && Writes() == 3 &&
                        observer.ReadSetting(key) == face && main.FontFamily.Name == face && settings.FontFamily.Name == face,
                        "a face with unreadable tables cannot replace a working font by manual input");

                    database.WriteSetting(key, unreadable[0]);
                    var recovered = new MainWindowViewModel(observer);
                    try
                    {
                        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(recovered.Settings, null);
                        var restored = new MainWindow { DataContext = recovered };
                        try
                        {
                            restored.Show();
                            Pump(100);
                            Require(restored.FontFamily.Equals(original) && recovered.Settings.HasInterfaceFontError &&
                                recovered.Settings.CanResetInterfaceFont && recovered.Settings.InterfaceFontDraft == unreadable[0] &&
                                observer.ReadSetting(key) == unreadable[0] && Writes() == 4,
                                "a persisted unreadable face keeps the default and stays recoverable without a rewrite");
                        }
                        finally { restored.Close(); }
                    }
                    finally { Close(recovered); }
                    Console.WriteLine("Unreadable Skia tables: picker, manual input and cold restoration protected.");
                }

                void Filter(string query)
                {
                    search.Focus();
                    search.SelectAll();
                    settings.KeyTextInput(query);
                    Pump(120);
                    Require(search.Text == query, "native input reached the popup search, not the manual font field");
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
    }
}
