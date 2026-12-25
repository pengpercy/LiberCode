using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
    internal static void NativeProjectActionEditRetainsShortcut()
    {
        // Frozen useProjectScriptSettings.browser.test.tsx:136: project and
        // environment action name/command changes retain existing binding.
        // Native local scopes store the chord inline; no remote keybinding requests.
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var fixture = Directory.CreateTempSubdirectory("libercode-action-edit-binding-");
        try
        {
            var db = Path.Combine(fixture.FullName, "settings.db");
            var projectRoot = fixture.CreateSubdirectory("project").FullName;
            var peerRoot = fixture.CreateSubdirectory("peer").FullName;
            var projectKey = ProjectConfiguration.SettingKey("project");
            var peerKey = ProjectConfiguration.SettingKey("peer");
            var globalKey = ProjectConfiguration.GlobalActionsKey;
            var lint = new ProjectAction("lint", "Lint", "vp lint", Shortcut: "Alt+Delete");
            var globalOther = new ProjectAction("global-other", "Global other", "inert global");
            var projectOther = new ProjectAction("project-other", "Project other", "inert project");
            var edited = lint with { Name = "Lint and fix", Command = "vp lint --fix" };
            var globalBefore = new ProjectConfiguration { Actions = [lint, globalOther] }.Serialize();
            var projectBefore = new ProjectConfiguration
            {
                Pinned = true, OverridesActions = true, Actions = [lint, projectOther]
            }.Serialize();
            var peerBefore = new ProjectConfiguration { Title = "Peer before" }.Serialize();
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSettings([
                ("project.location:project", projectRoot), (projectKey, projectBefore),
                ("project.location:peer", peerRoot), (peerKey, peerBefore),
                (globalKey, globalBefore)
            ]);
            var vm = new MainWindowViewModel(store);
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            settings.OpenPage("Projects");
            var project = vm.Projects.Single(option => option.Id == "project");
            settings.SelectedProject = project;
            var window = new SettingsWindow { DataContext = settings, Width = 1100, Height = 970 };
            window.Show();
            try
            {
                Pump(160);
                var global = window.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.SelectGlobalProjectSettingsCommand));
                Press(global);
                Require(settings.SelectedProject is null && !settings.CanRunProjectActions,
                    "global action editor is mounted without an execution target");
                EditAndSave(globalKey, projectKey, projectBefore, globalOther, "Peer after global editor opened");
                using var reader = new SqliteOrchestrationEngine(db);
                var committedGlobal = reader.ReadSetting(globalKey)!;
                Require(ProjectConfiguration.Read(committedGlobal).Actions.SequenceEqual([edited, globalOther]),
                    "global edited action retains its exact id, shortcut and other fields");

                // Setup the selected local project independently, then edit via
                // the same mounted native fields and Save pointer route.
                settings.SelectedProject = project;
                Pump(140);
                Require(ReferenceEquals(settings.SelectedProject, project) && settings.HasProjectActionOverride &&
                    settings.ProjectActions.SequenceEqual([lint, projectOther]),
                    "selected project has its own unchanged local action despite same global action id");
                EditAndSave(projectKey, globalKey, committedGlobal, projectOther, "Peer after project editor opened");
                Require(ProjectConfiguration.Read(reader.ReadSetting(projectKey)).Pinned,
                    "editing the project action preserves the unrelated project pin");
                Require(!Directory.EnumerateFileSystemEntries(projectRoot).Any() &&
                    !Directory.EnumerateFileSystemEntries(peerRoot).Any(),
                    "no fixture action was executed");
                Console.WriteLine("Native action edits: global and local project names and commands retain exact shortcut/id, sibling scope and peer SQLite changes, no execution.");

                void EditAndSave(string selectedKey, string otherKey, string otherBefore, ProjectAction sibling, string peerTitle)
                {
                    Require(settings.ProjectActions.SequenceEqual([lint, sibling]), "current scoped action list exactly matches fixture");
                    OpenEditor();
                    Require(Field("操作名称", "Action name").Text == lint.Name &&
                        Field("Shell 命令", "Shell command").Text == lint.Command &&
                        Field("快捷键", "Shortcuts").Text == lint.Shortcut,
                        "actual original name, command and shortcut are visible in editor");
                    Fill("操作名称", "Action name", edited.Name);
                    Fill("Shell 命令", "Shell command", edited.Command);
                    Require(Field("快捷键", "Shortcuts").Text == lint.Shortcut && settings.ActionShortcut == lint.Shortcut,
                        "native fields leave the shortcut intact before Save");

                    var peerUpdated = new ProjectConfiguration { Title = peerTitle }.Serialize();
                    using var peerWriter = new SqliteOrchestrationEngine(db);
                    peerWriter.WriteSetting(peerKey, peerUpdated);
                    Require(peerWriter.ReadSetting(otherKey) == otherBefore &&
                        ProjectConfiguration.Read(peerWriter.ReadSetting(selectedKey)).Actions.SequenceEqual([lint, sibling]),
                        "independent peer writer changes only unrelated project after native editor opens");
                    Press(window.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.SaveProjectActionCommand)));
                    Require(!settings.IsProjectActionEditorOpen && !settings.HasProjectSettingsFeedback,
                        "actual native Save succeeds without altering shortcut");
                    using var reopened = new SqliteOrchestrationEngine(db);
                    var saved = ProjectConfiguration.Read(reopened.ReadSetting(selectedKey));
                    Require(saved.Actions.SequenceEqual([edited, sibling]) && saved.ActionApprovals is not { Count: > 0 } &&
                        reopened.ReadSetting(otherKey) == otherBefore && reopened.ReadSetting(peerKey) == peerUpdated,
                        "independent SQLite reopen sees exact name/command/chord/id and untouched peer/scope, no approvals");
                    OpenEditor();
                    Require(Field("操作名称", "Action name").Text == edited.Name &&
                        Field("Shell 命令", "Shell command").Text == edited.Command &&
                        Field("快捷键", "Shortcuts").Text == lint.Shortcut,
                        "actual reopened editor displays edited name, command and retained binding");
                    Press(window.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.CancelProjectActionCommand)));
                    Require(!settings.IsProjectActionEditorOpen, "reopened editor is closed without further write");
                }

                void OpenEditor()
                {
                    Press(window.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.EditProjectActionCommand) &&
                        button.CommandParameter is ProjectAction { Id: "lint" }));
                    Require(settings.IsProjectActionEditorOpen, "actual scoped edit action opens its editor");
                }

                TextBox Field(string zh, string en) => window.GetVisualDescendants().OfType<TextBox>().Single(field =>
                    field.IsEffectivelyVisible && (field.PlaceholderText == zh || field.PlaceholderText == en));

                void Fill(string zh, string en, string value)
                {
                    var field = Field(zh, en);
                    field.BringIntoView();
                    Pump(80);
                    var point = Center(field, window);
                    Require(window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(field, hit) || field.IsVisualAncestorOf(hit)), "native field owns pointer hit");
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(60);
                    Require(field.IsFocused, "actual pointer input focuses the mounted editor field");
                    var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.A, mod, default, null);
                    window.KeyRelease(Key.A, mod, default, null);
                    window.KeyTextInput(value);
                    Pump(80);
                    Require(field.Text == value, "actual native input replaces the selected field value");
                }

                void Press(Button button)
                {
                    button.BringIntoView();
                    Pump(80);
                    Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "native action button owns pointer hit");
                    Click(window, button);
                }
            }
            finally
            {
                if (window.IsVisible) window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
