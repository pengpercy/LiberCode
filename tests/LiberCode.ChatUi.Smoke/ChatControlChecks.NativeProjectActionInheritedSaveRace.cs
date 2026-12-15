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
    internal static void NativeProjectActionInheritedSaveRace()
    {
        // A real peer publishes new inherited global actions between editor
        // open and native Save. No provider or command process is started.
        var fixture = Directory.CreateTempSubdirectory("libercode-project-action-inherited-race-");
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        try
        {
            var db = Path.Combine(fixture.FullName, "settings.db");
            var root = fixture.CreateSubdirectory("project").FullName;
            const string id = "global-peer-project";
            var key = ProjectConfiguration.SettingKey(id);
            const string candidateName = "Run Tests";
            const string candidateCommand = "printf candidate > candidate-must-not-run.txt";
            var oldGlobal = new ProjectConfiguration
            {
                Actions = [new("run-tests", "Global Run Tests", "printf stale > stale-must-not-run.txt")]
            }.Serialize();
            var peerGlobal = new ProjectConfiguration
            {
                Actions = [new("run-tests", "Peer Global Tests", "printf peer > peer-must-not-run.txt")]
            }.Serialize();
            var before = new ProjectConfiguration { Pinned = true }.Serialize();
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSettings([("project.location:" + id, root), (key, before), (ProjectConfiguration.GlobalActionsKey, oldGlobal)]);
            var vm = new MainWindowViewModel(store);
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            settings.SelectedProject = vm.Projects.Single(option => option.Id == id);
            var view = new ProjectSettingsView { DataContext = settings };
            var window = new Window { Width = 980, Height = 900, Content = new ScrollViewer { Content = view } };
            window.Show();
            try
            {
                Pump(150);
                Require(!settings.HasProjectActionOverride && settings.ProjectActions is
                    [{ Id: "run-tests", Name: "Global Run Tests" }],
                    "the mounted project really inherits the initial global action without a local override");
                var add = view.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.EditProjectActionCommand) &&
                    button.CommandParameter is null);
                Press(add);
                Fill("操作名称", "Action name", candidateName);
                Fill("Shell 命令", "Shell command", candidateCommand);

                using var peer = new SqliteOrchestrationEngine(db);
                peer.WriteSetting(ProjectConfiguration.GlobalActionsKey, peerGlobal);
                Require(peer.ReadSetting(key) == before && peer.ReadSetting(ProjectConfiguration.GlobalActionsKey) == peerGlobal &&
                    settings.IsProjectActionEditorOpen && settings.ProjectActions is [{ Id: "run-tests", Name: "Global Run Tests" }],
                    "the independent SQLite writer updated only global actions after the actual editor captured its baseline");
                var save = view.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, settings.SaveProjectActionCommand));
                Press(save);

                using var reopened = new SqliteOrchestrationEngine(db);
                Require(reopened.ReadSetting(key) == before &&
                    reopened.ReadSetting(ProjectConfiguration.GlobalActionsKey) == peerGlobal,
                    "native Save cannot turn the stale inherited command into a local override or overwrite the peer's global row");
                Require(settings.IsProjectActionEditorOpen && settings.HasProjectSettingsFeedback &&
                    settings.ActionName == candidateName && settings.ActionCommand == candidateCommand &&
                    !settings.HasProjectActionOverride,
                    "the rejected stale save retains the actual editor, typed command and ownership");
                Require(!Directory.EnumerateFileSystemEntries(root).Any(),
                    "neither the inherited action, the peer action, nor the unsaved candidate is executed");

                void Fill(string zh, string en, string text)
                {
                    var field = view.GetVisualDescendants().OfType<TextBox>().Single(control =>
                        control.IsEffectivelyVisible && (control.PlaceholderText == zh || control.PlaceholderText == en));
                    field.BringIntoView();
                    Pump(80);
                    Require(field.Focus(), "the mounted action field is focused");
                    window.KeyTextInput(text);
                    Pump(60);
                    Require(field.Text == text, "the actual editor received native input");
                }

                void Press(Button button)
                {
                    button.BringIntoView();
                    Pump(80);
                    Require(button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                        "the real action editor button owns its pointer hit point");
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
