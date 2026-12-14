using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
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
    internal static void NativeThreadPanelShortcut()
    {
        const string key = "client.shortcuts.threadPanelAlternate";
        const string draft = "Keep this unsent draft";
        var temp = Directory.CreateTempSubdirectory("lc-details-keys-");
        var path = Path.Combine(temp.FullName, "device.db");
        try
        {
            foreach (var reopened in new[] { false, true })
            {
                using var db = new SqliteOrchestrationEngine(path);
                if (!reopened) db.CreateThread("details-keys", "Fixture", "Details shortcut", Selection);
                // The static workspace mounts the real drawer and details without a shell or Git refresh.
                var vm = new MainWindowViewModel(db, staticPreview: true)
                {
                    IsSidebarOpen = true, IsTerminalOpen = false, IsRightPanelOpen = false,
                    IsThreadDetailsOpen = false, ComposerText = draft
                };
                typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(vm.Settings,
                    new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                        _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
                typeof(SettingsViewModel).GetMethod("BindPickerShortcuts", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm.Settings, [(Func<string, string?>)db.ReadSetting, (Action<string, string>)db.WriteSetting, db]);
                var window = new MainWindow { Width = 1420, Height = 800, DataContext = vm };
                window.Show();
                window.Activate();
                try
                {
                    Pump(330);
                    var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                    var pane = window.FindControl<Border>("DetailsPane")!;
                    var popup = window.FindControl<Popup>("DetailsPopup")!;
                    var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    var standard = primary | RawInputModifiers.Shift;
                    var custom = standard | RawInputModifiers.Alt;
                    bool Open() => vm.ShowInlineThreadDetails && vm.IsThreadDetailsOpen && pane.IsEffectivelyVisible &&
                        pane.Child is ThreadDetails { IsEffectivelyVisible: true } && !popup.IsOpen;
                    bool Closed() => !vm.IsThreadDetailsOpen && !pane.IsEffectivelyVisible && !popup.IsOpen;
                    Require(window.IsActive && vm.ActiveThread is not null && Closed() && editor.Focus() &&
                        window.FindControl<Button>("ClosedPanelDetailsButton")!.IsEffectivelyVisible,
                        "the visible conversation starts with the actual details control closed");
                    if (!reopened)
                    {
                        Console.WriteLine("Thread details shortcuts: ready on the original closed conversation.");
                        Press(standard);
                        Require(Open() && vm.IsSidebarOpen && !vm.IsRightPanelOpen,
                            "Mod+Shift+B must open conversation details without toggling the inspector or sidebar");
                        Press(standard);
                        Require(Closed() && db.ReadSetting(key) is null, "the unconfigured shortcut closes the same panel");
                        Sql($"CREATE TRIGGER deny_panel BEFORE INSERT ON app_settings WHEN NEW.key = '{key}' " +
                            "BEGIN SELECT RAISE(ABORT, 'fixture denied'); END;");
                        Toggle(denied: true);
                        Sql("DROP TRIGGER deny_panel");
                        Press(custom);
                        Require(Closed() && db.ReadSetting(key) is null, "a rejected preference never takes effect");
                        Press(standard);
                        Require(Open(), "the original chord survives a rejected change");
                        Press(standard);
                        Toggle(denied: false);
                    }

                    Require(Closed() && db.ReadSetting(key) == "true" && editor.Focus(), "the alternate preference is durable");
                    Press(standard);
                    Require(Closed(), "the replaced default is not a second shortcut");
                    var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
                    presenter.PreeditText = "未确定";
                    try { Press(custom); }
                    finally { presenter.PreeditText = ""; }
                    Require(Closed(), "preedit belongs to the composer");
                    vm.IsComposerMenuOpen = true;
                    try { Press(custom); }
                    finally { vm.IsComposerMenuOpen = false; }
                    Require(Closed(), "the composer menu retains input ownership");
                    var project = vm.Projects.Single(p => p.Id == vm.ActiveThread!.ProjectId);
                    var original = project.Configuration;
                    project.Configuration = original with
                    {
                        Actions = [new ProjectAction("a", "A", "", Shortcut: "mod+alt+shift+b"),
                                   new ProjectAction("b", "B", "", Shortcut: "mod+alt+shift+b")]
                    };
                    Press(custom);
                    project.Configuration = original;
                    Require(Closed(), "ambiguous project bindings do not fall through to details");
                    vm.ToggleTerminalCommand.Execute(null);
                    Pump(330);
                    var canvas = window.FindControl<TerminalDrawer>("Terminal")!.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                    Require(vm.ActiveTerminal is { WorkingDirectory: null } && canvas.IsEffectivelyVisible &&
                        canvas.Focus() && canvas.IsFocused, "an inert mounted terminal owns keyboard input");
                    Press(custom);
                    Require(Closed() && editor.Focus(), "terminal input is not a window shortcut");
                    Down(custom);
                    Require(Open(), "the user's chord opens the real details view");
                    Down(custom);
                    Up(custom);
                    Require(Open(), "a held key cannot toggle twice");
                    Press(custom);
                    Require(Closed(), "a fresh press closes details");
                    if (reopened)
                    {
                        vm.Settings.OpenPage("Keybindings");
                        vm.Settings.RestoreDefaults(vm.Settings.SelectedPage!);
                        Press(custom);
                        Require(Closed() && db.ReadSetting(key) == "false", "page reset retires the alternate");
                        Press(standard);
                        Require(Open(), "page reset restores default dispatch");
                        Press(standard);
                        window.Width = 950;
                        Pump(320);
                        Press(standard);
                        Require(popup.IsOpen && popup.Child is ThreadDetails && !pane.IsEffectivelyVisible,
                            "a compact workspace reuses the existing details popup");
                        Press(standard);
                        Require(!popup.IsOpen, "the same key dismisses the compact details popup");
                    }
                    Require(vm.ComposerText == draft && editor.Text == draft && vm.IsSidebarOpen && !vm.IsRightPanelOpen &&
                        vm.ActiveThread is { Turns.Count: 0 } active && active.ThreadId == db.ListThreads().Single().ThreadId,
                        "no send, navigation, sidebar or inspector action occurred");
                    Console.WriteLine($"Thread details shortcuts: reopened={reopened}; draft preserved.");

                    void Down(RawInputModifiers modifiers)
                    {
                        window.KeyPress(Key.B, modifiers, PhysicalKey.B, "B");
                        Pump(300);
                    }
                    void Up(RawInputModifiers modifiers) => window.KeyRelease(Key.B, modifiers, PhysicalKey.B, "B");
                    void Press(RawInputModifiers modifiers) { Down(modifiers); Up(modifiers); }

                    void Toggle(bool denied)
                    {
                        vm.Settings.OpenPage("Keybindings");
                        var settings = new SettingsWindow { Width = 1000, Height = 820, DataContext = vm.Settings };
                        settings.Show();
                        settings.Activate();
                        try
                        {
                            Pump(260);
                            var toggle = settings.GetVisualDescendants().OfType<ToggleSwitch>().Single(c =>
                                c.IsEffectivelyVisible && c.DataContext is SettingRowViewModel { Name: "会话详情使用备用快捷键" });
                            toggle.BringIntoView();
                            Pump(150);
                            var hit = settings.InputHitTest(Center(toggle, settings)) as Visual;
                            var row = (SettingRowViewModel)toggle.DataContext!;
                            var help = row.Help;
                            Require(toggle.IsChecked == false && hit is not null && (hit == toggle || toggle.IsVisualAncestorOf(hit)),
                                "the preference owns its visible hit target");
                            Click(settings, toggle, 260);
                            Require(toggle.IsChecked == !denied && row.IsEnabled == !denied && (!denied || row.Help != help),
                                "the visible switch reports the committed state and a rejected write");
                        }
                        finally { settings.Close(); }
                        window.Activate();
                        Pump(180);
                        Require(window.IsActive && editor.Focus(), "return to the same composer after settings");
                    }
                }
                finally
                {
                    window.Close();
                    foreach (var terminal in vm.Terminals) terminal.Dispose();
                }
            }
        }
        finally { temp.Delete(recursive: true); }

        void Sql(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
    }
}
