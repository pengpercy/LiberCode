using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeVoiceDictionaryPunctuation()
    {
        const string term = "O'Reilly", alias = "\"Oh Really\"", key = "voice:custom-words";
        var root = Directory.CreateTempSubdirectory("lc-voice-dictionary-");
        var dbPath = Path.Combine(root.FullName, "fixture.db");
        try
        {
            using (var db = new SqliteOrchestrationEngine(dbPath))
                Visit(db, window =>
                {
                    var input = Visible<TextBox>(window, "VoiceDictionaryTermInput");
                    Require(input is not null, "W1046 red: the actual Chat voice settings must provide a dictionary term editor.");
                    Enter(window, input!, term);
                    WaitFor(() => Entry(db.ReadSetting(key), term, []), "the term editor preserves the apostrophe in SQLite");
                    Button? aliasButton = null;
                    WaitFor(() => (aliasButton = Visible<Button>(window, "VoiceDictionaryAddAlias")) is not null,
                        "the saved dictionary term exposes its add-alias control");
                    aliasButton!.BringIntoView(); Pump(80); Click(window, aliasButton);
                    TextBox? aliasInput = null;
                    WaitFor(() => (aliasInput = Visible<TextBox>(window, "VoiceDictionaryAliasInput")) is not null,
                        "the mounted term's alias editor opened on click");
                    Enter(window, aliasInput!, alias);
                    WaitFor(() => Entry(db.ReadSetting(key), term, [alias]) &&
                        Visible<TextBlock>(window, "VoiceDictionarySavedAlias")?.Text == alias,
                        "SQLite and mounted UI preserve both literal quotation marks");
                });
            using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(dbPath))
                Visit(reopened, window => WaitFor(() => Entry(reopened.ReadSetting(key), term, [alias]) &&
                    Visible<TextBlock>(window, "VoiceDictionarySavedAlias")?.Text == alias &&
                    Visible<Button>(window, "VoiceDictionaryAddAlias")?.DataContext is { } row &&
                    row.GetType().GetProperty("Term")?.GetValue(row) as string == term,
                    "a fresh native settings window reloads the exact saved term and alias"));
            Console.WriteLine("Native voice dictionary: quoted alias and apostrophe survive real settings and SQLite reopen.");
        }
        finally { root.Delete(recursive: true); }

        static T? Visible<T>(SettingsWindow window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().SingleOrDefault(x => x.Name == name && x.IsEffectivelyVisible);

        static bool Entry(string? raw, string term, string[] aliases)
        {
            if (string.IsNullOrEmpty(raw)) return false;
            using var json = JsonDocument.Parse(raw);
            var entries = json.RootElement.EnumerateArray().ToArray();
            return entries.Length == 1 && entries[0].GetProperty("term").GetString() == term &&
                entries[0].GetProperty("aliases").EnumerateArray().Select(a => a.GetString()).SequenceEqual(aliases);
        }

        static void Enter(SettingsWindow window, TextBox field, string text)
        {
            field.BringIntoView();
            Pump(80);
            Require(field.Focus(), "the real settings editor receives keyboard input");
            window.KeyTextInput(text);
            Require(field.Text == text, "raw punctuation reached the real editor before saving");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }

        static void Visit(SqliteOrchestrationEngine db, Action<SettingsWindow> body)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var vm = new MainWindowViewModel(db);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.Settings.OpenPage("Chat");
            var window = new SettingsWindow { DataContext = vm.Settings, Width = 1050, Height = 900 };
            window.Show();
            window.Activate();
            try
            {
                WaitFor(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible &&
                    c.DataContext is SettingRowViewModel { Name: "本机听写语言" }),
                    "actual Chat settings and existing local dictation language are mounted");
                body(window);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
    }
}
