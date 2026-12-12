using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectSettingRepairGuard()
    {
        // Frozen serverSettings.test.ts:360, native project settings in temporary SQLite only.
        const string stored = """{"pinned":true,"workspace":"local","future":{"flag":42}}""";
        const string broken = "{ \"responseStreamingMode\": \"turn\", ";
        const string sentinel = """{"title":"Other", "pinned":false}""";
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("project-setting-guard-");
        try
        {
            var database = Path.Combine(root.FullName, "settings.db");
            var key = ProjectConfiguration.SettingKey("a");
            var neighbor = ProjectConfiguration.SettingKey("b");
            var cold = ProjectConfiguration.SettingKey("c");
            var fresh = ProjectConfiguration.SettingKey("d");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSettings([
                ("project.location:a", root.CreateSubdirectory("a").FullName), (key, stored),
                ("project.location:b", root.CreateSubdirectory("b").FullName), (neighbor, sentinel),
                ("project.location:c", root.CreateSubdirectory("c").FullName), (cold, broken),
                ("project.location:d", root.CreateSubdirectory("d").FullName)
            ]);
            var vm = new MainWindowViewModel(store);
            var window = new Window { Width = 960, Height = 780 };
            try
            {
                var settings = vm.Settings;
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
                var project = vm.Projects.Single(p => p.Id == "a");
                settings.SelectedProject = project;
                var view = new ProjectSettingsView { DataContext = settings };
                window.Content = new ScrollViewer { Content = view };
                window.Show();
                Pump(180);
                var pin = view.GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle =>
                    toggle.IsEffectivelyVisible && AutomationProperties.GetName(toggle) is "Pin project" or "置顶项目");
                Require(pin.IsChecked == true && project.Configuration.Pinned && project.Configuration.Workspace == "local" &&
                    !settings.HasProjectSettingsFeedback && store.ReadSetting(key) == stored, "load a valid pinned project first");

                settings.ProjectNameInput = "Keep this unsaved name";
                using var peer = new SqliteOrchestrationEngine(database);
                peer.WriteSetting(key, broken);
                Require(store.ReadSetting(key) == broken && pin.IsChecked == true, "the mounted view now has a stale valid snapshot");
                Click(window, pin);
                Pump(120);
                using var reopened = new SqliteOrchestrationEngine(database);
                var retained = reopened.ReadSetting(key) == broken;
                var unpinned = pin.IsChecked == false && !settings.ProjectPinned && !project.Configuration.Pinned;
                Require(retained, $"Project settings overwrite: unpinned={unpinned}, feedback={settings.HasProjectSettingsFeedback}.");
                Require(pin.IsChecked == true && settings.ProjectPinned && project.Configuration.Pinned &&
                    settings.ProjectNameInput == "Keep this unsaved name" &&
                    project.Configuration.Workspace == "local" && VisibleWarning() && reopened.ReadSetting(neighbor) == sentinel,
                    "the failed edit rolls back the switch, warns visibly and leaves the neighboring row alone");

                peer.WriteSetting(key, stored);
                Click(window, pin);
                Pump(90);
                using var valid = JsonDocument.Parse(reopened.ReadSetting(key)!);
                Require(!settings.HasProjectSettingsFeedback && pin.IsChecked == false && !project.Configuration.Pinned &&
                    !valid.RootElement.GetProperty("pinned").GetBoolean() && valid.RootElement.GetProperty("workspace").GetString() == "local" &&
                    valid.RootElement.GetProperty("future").GetProperty("flag").GetInt32() == 42,
                    "after repair the same switch can save without dropping known or unknown fields");

                settings.SelectedProject = vm.Projects.Single(p => p.Id == "c");
                Pump(130);
                Require(!settings.HasProjectSettingsFeedback && pin.IsChecked == false && reopened.ReadSetting(cold) == broken,
                    "a malformed setting at startup may display defaults but cannot be silently reset");
                Click(window, pin);
                Pump(120);
                Require(pin.IsChecked == false && !settings.ProjectPinned && VisibleWarning() && reopened.ReadSetting(cold) == broken,
                    "default display is not authority to overwrite a damaged project");

                settings.SelectedProject = vm.Projects.Single(p => p.Id == "d");
                Pump(130);
                Require(reopened.ReadSetting(fresh) is null && !settings.HasProjectSettingsFeedback, "the fourth project has no saved document");
                Click(window, pin);
                Pump(90);
                Require(pin.IsChecked == true && settings.ProjectPinned && !settings.HasProjectSettingsFeedback &&
                    ProjectConfiguration.Read(reopened.ReadSetting(fresh)).Pinned && reopened.ReadSetting(cold) == broken &&
                    reopened.ReadSetting(neighbor) == sentinel, "an absent setting remains writable and independent of the malformed row");

                bool VisibleWarning() => settings.HasProjectSettingsFeedback &&
                    settings.ProjectSettingsFeedback is "无法读取项目设置，未保存更改。" or "Could not read the project settings. Changes were not saved." &&
                    view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                        t.Bounds.Height > 0 && t.Text == settings.ProjectSettingsFeedback);
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
