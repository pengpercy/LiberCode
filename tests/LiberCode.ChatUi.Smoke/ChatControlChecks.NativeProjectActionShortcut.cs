using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectActionShortcut()
    {
        // Frozen projectScriptEditor.browser.test.tsx:45. Global actions have no run button.
        var folder = Directory.CreateTempSubdirectory("libercode-project-key-");
        try
        {
            var database = Path.Combine(folder.FullName, "actions.db");
            using var store = new SqliteOrchestrationEngine(database);
            var target = new ProjectAction("manual", "Manual", "inert fixture");
            var initial = new ProjectConfiguration { Actions = [target] };
            store.WriteSetting(ProjectConfiguration.GlobalActionsKey, initial.Serialize());
            var settings = new MainWindowViewModel(store).Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settings, null);
            settings.OpenPage("Projects");
            var window = new SettingsWindow { DataContext = settings, Width = 1100, Height = 970 };
            window.Show();
            try
            {
                Pump(160);
                settings.SelectGlobalProjectSettingsCommand.Execute(null);
                Pump(90);
                Require(settings.SelectedProject is null && !settings.CanRunProjectActions, "no action execution target is attached");
                var field = Edit();
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var primary = OperatingSystem.IsMacOS() ? "Meta" : "Ctrl";
                Press(Key.Back, mod);
                Require(field.Text == primary + "+Back" && settings.ActionShortcut == field.Text,
                    "the real action shortcut field records modified Backspace instead of deleting text");
                Press(Key.Back);
                Require(field.Text == "", "bare Backspace clears the whole chord");
                Press(Key.Delete, RawInputModifiers.Alt);
                Require(field.Text == "Alt+Delete", "modified Delete remains a shortcut");
                Press(Key.Delete);
                Require(field.Text == "", "bare Delete clears the whole chord");
                Press(Key.Escape, RawInputModifiers.Shift);
                Require(field.Text == "Shift+Escape" && settings.IsProjectActionEditorOpen && window.IsVisible,
                    "modified Escape is captured without closing settings");
                var presenter = field.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未确定";
                Press(Key.A, mod);
                presenter.PreeditText = "未确定";
                Press(Key.Escape);
                presenter.PreeditText = "";
                Press(Key.ImeProcessed, mod);
                Press(Key.DeadCharProcessed);
                Press(Key.LeftShift, RawInputModifiers.Shift);
                Require(field.Text == "Shift+Escape" && settings.IsProjectActionEditorOpen && field.IsFocused,
                    "composition, sentinel and modifier-only keys leave the action draft alone");
                Press(Key.Escape);
                Require(window.IsVisible && !settings.IsProjectActionEditorOpen && settings.ActionShortcut == "Shift+Escape" &&
                    settings.ProjectActions.Single().Shortcut is null, "bare Escape cancels only this editor without saving");

                field = Edit();
                Press(Key.F, mod);
                Require(field.IsFocused && field.Text == primary + "+F", "global search cannot intercept an attempted binding");
                Save();
                Require(settings.HasProjectSettingsFeedback && settings.IsProjectActionEditorOpen &&
                    settings.ProjectActions.Single().Shortcut is null, "the existing reserved chord policy still blocks saving");
                Require(field.Focus(), "the rejected binding can be replaced");
                Press(Key.Delete, RawInputModifiers.Alt);
                Save();
                Require(!settings.IsProjectActionEditorOpen && Edit().Text == "Alt+Delete",
                    "a saved action reopens with its recorded shortcut");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var saved = ProjectConfiguration.Read(reopened.ReadSetting(ProjectConfiguration.GlobalActionsKey));
                Require(saved.Actions.Single() == (target with { Shortcut = "Alt+Delete" }) && saved.ActionApprovals is not { Count: > 0 },
                    "the saved manual action changes only its chord, never lifecycle permission");
                Console.WriteLine("Native action shortcuts: modified edit keys, composition, cancel, reserved chord and SQLite reopen.");

                TextBox Edit()
                {
                    var edit = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, settings.EditProjectActionCommand) && b.CommandParameter is ProjectAction { Id: "manual" });
                    edit.BringIntoView();
                    Pump(80);
                    Click(window, edit);
                    var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible &&
                        t.PlaceholderText is "快捷键" or "Shortcuts");
                    box.BringIntoView();
                    Pump(80);
                    var point = Center(box, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(70);
                    Require(box.IsFocused, "the mounted action shortcut field takes pointer focus");
                    return box;
                }

                void Save()
                {
                    var save = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, settings.SaveProjectActionCommand));
                    save.BringIntoView();
                    Pump(90);
                    Click(window, save);
                }

                void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    window.KeyPress(key, modifiers, default, null);
                    if (window.IsVisible) window.KeyRelease(key, modifiers, default, null);
                    Pump(60);
                }
            }
            finally { if (window.IsVisible) window.Close(); }
        }
        finally { folder.Delete(recursive: true); }
    }
}
