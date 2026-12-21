using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen keybindings.test.ts:293: two chords for the same action. No script or provider.
    internal static void NativeAlternatePickerShortcut()
    {
        var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        const string spaceChord = "mod+alt+space";
        const string primary = "keybindings:modelPicker.toggle";
        const string alternate = "keybindings:modelPicker.toggle.alternate";
        const string drawer = "client.shortcuts.localTerminalDrawer";
        var temp = Directory.CreateTempSubdirectory("lc-picker-alternate-");
        var path = Path.Combine(temp.FullName, "device.db");
        try
        {
            using var db = new SqliteOrchestrationEngine(path);
            db.CreateThread("alternate", "Fixture", "Keyboard", Selection);
            db.WriteSetting(drawer, "true");
            var vm = Preview(db);
            vm.Settings.OpenPage("Keybindings");
            var settings = new SettingsWindow { Width = 1050, Height = 900, DataContext = vm.Settings };
            settings.Show();
            try
            {
                Pump(200);
                Button? Recorder(string name) => settings.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.Name == "RecordPickerShortcut" && b.IsEffectivelyVisible &&
                    b.DataContext is SettingRowViewModel row && row.Name == name);
                var main = Recorder("打开或关闭模型选择器")!;
                var extra = Recorder("模型选择器备用快捷键");
                Require(extra is not null, "the native model picker settings need a separate alternate shortcut recorder");
                var row = (SettingRowViewModel)extra!.DataContext!;
                var field = settings.GetVisualDescendants().OfType<TextBox>().Single(x =>
                    x.IsEffectivelyVisible && ReferenceEquals(x.DataContext, row));
                Require(row.Value == "off" && db.ReadSetting(alternate) is null, "the second chord starts disabled");
                Record(main, Key.F7);
                var help = row.Help;
                Record(extra, Key.F7);
                Require(row.Value == "off" && field.Text == "off" && row.Help != help &&
                    db.ReadSetting(primary) == "f7" && db.ReadSetting(alternate) is null,
                    "a primary conflict cannot overwrite either owner or leave a false recorded key");
                Deny();
                Record(extra, Key.F8);
                Require(row.Value == "off" && field.Text == "off" && row.Help != help && db.ReadSetting(alternate) is null,
                    "a failed save restores the displayed value after the two-way update");
                Allow();
                Record(extra, Key.F8);
                Require(db.ReadSetting(primary) == "f7" && db.ReadSetting(alternate) == "f8" &&
                    field.Text == "f8" && row.Help == help, "an identical retry succeeds and preserves the primary chord");
                Record(main, Key.F8);
                Require(((SettingRowViewModel)main.DataContext!).Value == "f7" && db.ReadSetting(primary) == "f7",
                    "a rejected primary recording also restores its last saved chord");
                row.Value = "off";
                Record(main, Key.F8);
                Require(db.ReadSetting(primary) == "f8" && db.ReadSetting(alternate) == "off",
                    "the identical rejected chord can be recorded again after the other owner releases it");
                Record(main, Key.F7);
                Require(field.Focus(), "the alternate accepts manual input");
                field.SelectAll();
                settings.KeyTextInput("f7");
                Pump(100);
                Require(field.Text == "f7" && row.Value == "f7" && row.Help != help &&
                    db.ReadSetting(primary) == "f7" && db.ReadSetting(alternate) == "off",
                    "conflicting manual text stays editable without becoming active");
                Record(main, Key.F9);
                Require(row.Value == "f7" && field.Text == "f7" && db.ReadSetting(primary) == "f9" &&
                    db.ReadSetting(alternate) == "off", "releasing F7 must not implicitly accept pending text");
                Sql($"CREATE TRIGGER count_retry BEFORE INSERT ON app_settings WHEN NEW.key = '{alternate}' " +
                    "BEGIN INSERT INTO app_settings(key, value) VALUES ('fixture.retry', NEW.value) " +
                    "ON CONFLICT(key) DO UPDATE SET value = value || ',' || excluded.value; END;");
                Record(extra, Key.F7);
                Require(db.ReadSetting(alternate) == "f7" && row.Help == help && db.ReadSetting("fixture.retry") == "f7",
                    "recording the same pending text must revalidate and save exactly once without clearing it");
                Record(extra, Key.F7);
                Require(db.ReadSetting("fixture.retry") == "f7", "an already saved chord needs no duplicate write");
                Sql("DROP TRIGGER count_retry;");
                Record(extra, Key.Space, mod | RawInputModifiers.Alt);
                Require(row.Value == spaceChord && field.Text == spaceChord && db.ReadSetting(alternate) == spaceChord,
                    "native model picker space chord red: recording physical Mod+Alt+Space saves the canonical alternate");
                Record(main, Key.F7);

                void Record(Button button, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    button.BringIntoView();
                    Pump(100);
                    Click(settings, button);
                    Require(button.IsFocused, "the real recorder owns keyboard input");
                    Press(settings, key, modifiers);
                }
            }
            finally { settings.Close(); }

            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var current = Preview(reopened);
            current.ComposerText = "Unsent draft";
            var window = new MainWindow { Width = 1240, Height = 810, DataContext = current };
            window.Show();
            window.Activate();
            try
            {
                Pump(240);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var popup = composer.FindControl<Avalonia.Controls.Primitives.Popup>("ModelPopup")!;
                var search = composer.FindControl<ProviderModelPicker>("ModelPicker")!.FindControl<TextBox>("ModelSearchField")!;
                Toggle(Key.F7, true);
                Require(reopened.ReadSetting(alternate) == spaceChord, "the alternate Space chord is restored from SQLite");
                Require(editor.Focus(), "the composer owns the plain Space control vector");
                Press(window, Key.Space);
                Require(current.IsModelPickerOpen && popup.IsOpen, "plain Space does not toggle an open picker");
                Toggle(Key.Space, false, mod | RawInputModifiers.Alt);
                Toggle(Key.Space, true, mod | RawInputModifiers.Alt);
                Toggle(Key.F7, false);
                current.Settings.OpenPage("Keybindings");
                var page = current.Settings.SelectedPage!;
                var rows = page.Cards.SelectMany(card => card.Rows).ToArray();
                var main = rows.Single(r => r.Name == "打开或关闭模型选择器");
                var extra = rows.Single(r => r.Name == "模型选择器备用快捷键");
                // Deliberately claim the primary's default from the second slot.
                // Resetting rows one at a time would leave F7 active.
                extra.Value = "mod+shift+m";
                Require(db.ReadSetting(alternate) == "mod+shift+m", "the primary default is free after rebinding it to F7");
                Deny();
                current.Settings.RestoreDefaults(page);
                Pump(100);
                Require(db.ReadSetting(drawer) == "true" && db.ReadSetting(primary) == "f7" &&
                    db.ReadSetting(alternate) == "mod+shift+m" && main.Value == "f7" && extra.Value == "mod+shift+m",
                    "a failed whole-page reset rolls back both owners and the drawer setting");
                Allow();
                current.Settings.RestoreDefaults(page);
                Pump(100);
                Require(db.ReadSetting(drawer) == "false" && db.ReadSetting(primary) == "mod+shift+m" &&
                    db.ReadSetting(alternate) == "off" && main.Value == "mod+shift+m" && extra.Value == "off",
                    "reset restores the primary even though the alternate held its default");
                Toggle(Key.F7, false);
                Toggle(Key.F8, false);
                Press(window, Key.M, mod | RawInputModifiers.Shift);
                Require(current.IsModelPickerOpen && search.IsEffectivelyVisible && editor.Text == "Unsent draft" &&
                    db.ListThreads() is [{ Turns.Count: 0 }], "the default still opens the native picker without sending");
                Console.WriteLine("Alternate picker: F7/F8 open and close, conflict, denied retry, persisted reload, atomic reset.");

                void Toggle(Key key, bool open, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    if (!current.IsModelPickerOpen) Require(editor.Focus(), "the composer owns the next shortcut");
                    Press(window, key, modifiers);
                    Require(current.IsModelPickerOpen == open && popup.IsOpen == open && (!open || search.IsEffectivelyVisible),
                        $"{key} routes to the real model picker: expected open={open}");
                }
            }
            finally { window.Close(); }
        }
        finally { temp.Delete(recursive: true); }

        void Deny() => Sql($"CREATE TRIGGER deny_extra BEFORE INSERT ON app_settings WHEN NEW.key = '{alternate}' " +
            "BEGIN SELECT RAISE(ABORT, 'fixture denied'); END;");
        void Allow() => Sql("DROP TRIGGER deny_extra;");
        void Sql(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            var physical = key == Key.Space ? PhysicalKey.Space : PhysicalKey.None;
            var symbol = key == Key.Space ? " " : null;
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(160);
        }

        static MainWindowViewModel Preview(SqliteOrchestrationEngine store)
        {
            var vm = new MainWindowViewModel(store, staticPreview: true);
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(vm.Settings,
                new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                    _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
            typeof(SettingsViewModel).GetMethod("BindPickerShortcuts", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, [(Func<string, string?>)store.ReadSetting, (Action<string, string>)store.WriteSetting, store]);
            return vm;
        }
    }
}
