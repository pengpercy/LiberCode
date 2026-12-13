using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen keybindings.test.ts:218, native opt-in pair, not a general when interpreter.
    internal static void NativeDrawerKeybindings()
    {
        const string key = "client.shortcuts.localTerminalDrawer";
        const string draft = "Keep this unsent text";
        var temp = Directory.CreateTempSubdirectory("libercode-drawer-keys-");
        var database = Path.Combine(temp.FullName, "settings.sqlite");
        try
        {
            using (var db = new SqliteOrchestrationEngine(database))
            {
                db.CreateThread("drawer-keys", "Fixture", "Drawer shortcuts", Selection);
                Check(db, reopened: false);
            }
            using var reopened = new SqliteOrchestrationEngine(database);
            Check(reopened, reopened: true);
        }
        finally { temp.Delete(recursive: true); }

        void Check(SqliteOrchestrationEngine db, bool reopened)
        {
            // Static preview uses real drawer commands but never starts a shell or provider.
            var vm = new MainWindowViewModel(db, staticPreview: true)
            {
                IsTerminalOpen = false, IsRightPanelOpen = false, ComposerText = draft
            };
            // Bind only the disposable device store. A preview has no scheduled-task page;
            // provide its inert closed state so the scheduler scrim does not intercept clicks.
            typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(vm.Settings,
                new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                    _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
            typeof(SettingsViewModel).GetMethod("BindPickerShortcuts", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm.Settings, [(Func<string, string?>)db.ReadSetting, (Action<string, string>)db.WriteSetting, db]);
            var window = new MainWindow { Width = 1240, Height = 810, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                Pump(260);
                var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var drawer = window.FindControl<TerminalDrawer>("Terminal")!;
                var primary = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var add = mod | RawInputModifiers.Shift;
                void Split(RawInputModifiers extra = 0)
                {
                    window.KeyPress(Key.OemPipe, mod | extra, PhysicalKey.Backslash, "\\");
                    window.KeyRelease(Key.OemPipe, mod | extra, PhysicalKey.Backslash, "\\");
                }
                void New()
                {
                    window.KeyPress(Key.N, add, PhysicalKey.N, "N");
                    window.KeyRelease(Key.N, add, PhysicalKey.N, "N");
                }
                Require(editor.Focus() && vm.Terminals.Count == 0, "start outside the closed drawer");
                Split();
                New();
                Require(!vm.IsTerminalOpen && vm.Terminals.Count == 0, "neither chord opens a hidden drawer");
                vm.ToggleTerminalCommand.Execute(null);
                Pump(330);
                var first = vm.ActiveTerminal!;
                Require(window.IsActive && first is { WorkingDirectory: null } && vm.Terminals.Count == 1 &&
                    primary.IsEffectivelyVisible && ReferenceEquals(primary.Session, first) && editor.Focus(),
                    "an active local conversation has a mounted inert drawer and a focused editor");
                if (!reopened)
                {
                    Split();
                    New();
                    Require(vm.Terminals.Count == 1 && db.ReadSetting(key) is null, "the opt-in starts disabled");
                    Sql($"CREATE TRIGGER deny_drawer BEFORE INSERT ON app_settings WHEN NEW.key = '{key}' " +
                        "BEGIN SELECT RAISE(ABORT, 'fixture denied'); END;");
                    Toggle(enabled: false, denied: true);
                    Split();
                    New();
                    Require(vm.Terminals.Count == 1 && db.ReadSetting(key) is null,
                        "a failed save never changes dispatch or silently creates a binding");
                    Sql("DROP TRIGGER deny_drawer");
                    Toggle(enabled: false, denied: false);
                    Require(db.ReadSetting(key) == "true", "a fresh click persists after the failure");
                }

                Require(primary.Focus() && primary.IsFocused, "exercise the terminal's own input route");
                Split();
                New();
                Require(vm.Terminals.Count == 1 && editor.Focus(), "neither shortcut steals terminal input");
                var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未确定";
                try { Split(); New(); }
                finally { presenter.PreeditText = ""; }
                Split(RawInputModifiers.Alt);
                var project = vm.Projects.Single(p => p.Id == vm.ActiveThread!.ProjectId);
                var original = project.Configuration;
                project.Configuration = original with { Archived = true };
                Split();
                project.Configuration = original with { RemoteHost = "offline.invalid" };
                New();
                project.Configuration = original with
                {
                    Actions = [new ProjectAction("a", "A", "", Shortcut: "mod+shift+n"),
                               new ProjectAction("b", "B", "", Shortcut: "mod+shift+n")]
                };
                New();
                project.Configuration = original;
                Require(vm.Terminals.Count == 1 && vm.SecondaryTerminal is null && editor.IsFocused,
                    "IME, extra modifiers, archived/remote projects and ambiguous project bindings do not fall through");

                Split();
                Pump(160);
                var second = vm.SecondaryTerminal;
                Require(vm.IsTerminalSplitHorizontalView && vm.Terminals.Count == 2 && second is not null &&
                    ReferenceEquals(first, vm.ActiveTerminal) && drawer.GetVisualDescendants().OfType<TerminalCanvas>()
                        .Any(c => c.IsEffectivelyVisible && ReferenceEquals(c.Session, second)),
                    "Mod+backslash splits the actual visible drawer while the composer has focus");
                Require(editor.Focus(), "focus outside the split drawer");
                window.KeyPress(Key.N, add, PhysicalKey.N, "N");
                Pump(180);
                var added = vm.ActiveTerminal;
                Require(vm.Terminals.Count == 3 && added is not null && added != first && added != second &&
                    editor.Focus(), "Mod+Shift+N creates a new active tab rather than a conversation");
                window.KeyPress(Key.N, add, PhysicalKey.N, "N");
                window.KeyRelease(Key.N, add, PhysicalKey.N, "N");
                Require(vm.Terminals.Count == 3 && ReferenceEquals(vm.ActiveTerminal, added),
                    "holding the chord cannot create another tab even after refocusing the editor");
                New();
                Pump(140);
                Require(vm.Terminals.Count == 4 && vm.ActiveTerminal != added &&
                    vm.Terminals.All(t => t.WorkingDirectory is null && t.RemoteHost is null) &&
                    vm.ComposerText == draft && db.ListThreads().Single().Turns.Count == 0,
                    "a new press works; all tabs are display-only and the draft remains unsent");
                if (reopened)
                {
                    Toggle(enabled: true, denied: false);
                    New();
                    Require(db.ReadSetting(key) == "false" && vm.Terminals.Count == 4,
                        "the persisted switch can be turned off without closing the drawer");
                }

                void Toggle(bool enabled, bool denied)
                {
                    vm.Settings.OpenPage("Keybindings");
                    var settings = new SettingsWindow { Width = 960, Height = 780, DataContext = vm.Settings };
                    settings.Show();
                    settings.Activate();
                    try
                    {
                        Pump(260);
                        Require(vm.Settings.SelectedPage?.IsKeybindingsSection == true &&
                            settings.GetVisualDescendants().OfType<TextBox>().Any(c => c.IsEffectivelyVisible &&
                                c.DataContext is SettingRowViewModel { CanRecordPickerShortcut: true }),
                            "the real Keybindings page and picker fields are mounted");
                        var candidate = settings.GetVisualDescendants().OfType<ToggleSwitch>().SingleOrDefault(c =>
                            c.IsEffectivelyVisible && c.DataContext is SettingRowViewModel { Name: "本机终端快捷键" });
                        Require(candidate is { IsEffectivelyEnabled: true } && candidate.IsChecked == enabled,
                            "Keybindings needs a default-off local drawer shortcut switch");
                        var toggle = candidate ?? throw new InvalidOperationException("Missing drawer preference.");
                        toggle.BringIntoView();
                        Pump(140);
                        var row = (SettingRowViewModel)toggle.DataContext!;
                        var help = row.Help;
                        var hit = settings.InputHitTest(Center(toggle, settings)) as Visual;
                        Require(hit is not null && (hit == toggle || toggle.IsVisualAncestorOf(hit)),
                            "the visible drawer preference owns the pointer hit");
                        Click(settings, toggle, 260);
                        var expected = denied ? enabled : !enabled;
                        Require(toggle.IsChecked == expected && row.IsEnabled == expected && (!denied || row.Help != help) &&
                            settings.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                                t.IsEffectivelyVisible && ReferenceEquals(t.DataContext, row) && t.Text == row.Help),
                            $"post-click saved state and feedback; denied={denied}, switch={toggle.IsChecked}, row={row.IsEnabled}");
                    }
                    finally { settings.Close(); }
                    window.Activate();
                    Pump(140);
                    Require(window.IsActive && editor.Focus(), "the editor regains keyboard ownership");
                }
            }
            finally
            {
                window.Close();
                foreach (var terminal in vm.Terminals) terminal.Dispose();
            }
        }

        void Sql(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
