using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectActionReadableId()
    {
        // Frozen projectScripts.test.ts:24–28 through mounted Project Settings.
        var fixture = Directory.CreateTempSubdirectory("libercode-project-action-slug-");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            var path = Path.Combine(fixture.FullName, "settings.db");
            var projectRoot = fixture.CreateSubdirectory("project-a").FullName;
            var otherRoot = fixture.CreateSubdirectory("project-b").FullName;
            var key = ProjectConfiguration.SettingKey("project-a");
            var otherKey = ProjectConfiguration.SettingKey("project-b");
            const string legacyId = "fixture-opaque-stable-id";
            const string legacyCommand = "printf legacy > legacy-must-not-run.txt";
            const string first = "printf first > first-must-not-run.txt";
            const string second = "printf second > second-must-not-run.txt";
            const string fallback = "printf fallback > fallback-must-not-run.txt";
            var own = new ProjectConfiguration { OverridesActions = true, Actions = [new(legacyId, "Existing", legacyCommand)] };
            var peer = new ProjectConfiguration { OverridesActions = true,
                Actions = [new("run-tests", "Other project", "printf peer > peer-must-not-run.txt")] }.Serialize();
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSettings([("project.location:project-a", projectRoot), (key, own.Serialize()),
                ("project.location:project-b", otherRoot), (otherKey, peer)]);
            var vm = new MainWindowViewModel(store);
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            settings.SelectedProject = vm.Projects.Single(option => option.Id == "project-a");
            var view = new ProjectSettingsView { DataContext = settings };
            var window = new Window { Width = 980, Height = 900, Content = new ScrollViewer { Content = view } };
            window.Show();
            try
            {
                Pump(150);
                Require(settings.ProjectActions is [{ Id: legacyId, Name: "Existing" }],
                    "the real Project Settings pane owns the selected project's exact saved actions");

                Save("Run Tests", first);
                CheckSaved("Run Tests", "run-tests", first,
                    "W1024 red: creating Run Tests through mounted Project Settings must save the readable run-tests ID.");
                Save("Run Tests", second);
                CheckSaved("Run Tests", "run-tests-2", second,
                    "creating the identical name again allocates run-tests-2 without replacing run-tests");
                Save("!!!", fallback);
                CheckSaved("!!!", "script", fallback, "a punctuation-only name gets the non-empty script fallback");

                Save("Retitled original", null, legacyId);
                Save("Retitled Run Tests", null, "run-tests");
                CheckSaved("Retitled original", legacyId, legacyCommand, "editing a pre-existing saved action retains its explicit opaque ID");
                CheckSaved("Retitled Run Tests", "run-tests", first, "editing a new saved action name does not change its existing readable ID");
                using var reopened = new SqliteOrchestrationEngine(path);
                var saved = ProjectConfiguration.Read(reopened.ReadSetting(key));
                Require(saved.OverridesActions && saved.Actions.Select(a => (a.Id, a.Name, a.Command)).SequenceEqual(
                    [(legacyId, "Retitled original", legacyCommand), ("run-tests", "Retitled Run Tests", first),
                     ("run-tests-2", "Run Tests", second), ("script", "!!!", fallback)]),
                    "an independently reopened SQLite database retains all four exact action identities, names and inert command strings");
                Require(reopened.ReadSetting(otherKey) == peer &&
                    !Directory.EnumerateFileSystemEntries(projectRoot).Any() &&
                    !Directory.EnumerateFileSystemEntries(otherRoot).Any(),
                    "editing Project A never changes Project B or invokes any stored command");

                void Save(string name, string? command, string? existingId = null)
                {
                    var addOrEdit = view.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.EditProjectActionCommand) &&
                        (existingId is null ? button.CommandParameter is null :
                            button.CommandParameter is ProjectAction action && action.Id == existingId));
                    Press(addOrEdit);
                    Require(settings.IsProjectActionEditorOpen, "the actual Add or Edit control opens the current project's action editor");
                    var nameField = view.GetVisualDescendants().OfType<TextBox>().Single(field =>
                        field.IsEffectivelyVisible && field.PlaceholderText is "操作名称" or "Action name");
                    Fill(nameField, name);
                    if (command is not null)
                    {
                        var commandField = view.GetVisualDescendants().OfType<TextBox>().Single(field =>
                            field.IsEffectivelyVisible && field.PlaceholderText is "Shell 命令" or "Shell command");
                        Fill(commandField, command);
                    }
                    Require(settings.ActionName == name && (command is null || settings.ActionCommand == command),
                        "the real fields deliver the typed action name and command before saving");
                    var save = view.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.SaveProjectActionCommand));
                    Press(save);
                    Require(!settings.IsProjectActionEditorOpen, "the mounted Save action commits and closes the editor");
                }

                void CheckSaved(string name, string id, string command, string reason)
                {
                    var actions = ProjectConfiguration.Read(store.ReadSetting(key)).Actions;
                    Require(actions.Count(action => action.Id == id && action.Name == name && action.Command == command) == 1, reason);
                }

                void Fill(TextBox field, string text)
                {
                    field.BringIntoView();
                    Pump(80);
                    Require(field.Focus(), "the actual mounted action field takes keyboard focus");
                    field.SelectAll();
                    window.KeyTextInput(text);
                    Pump(60);
                    Require(field.Text == text, "the actual action field received its exact typed value");
                }

                void Press(Button button)
                {
                    button.BringIntoView();
                    Pump(80);
                    Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                        "the actual mounted settings button owns its pointer hit point");
                    Click(window, button);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
