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
    internal static void NativeProjectSettingRoundTrip()
    {
        // settings.test.ts:255, local SQLite analogue, not a server patch.
        const string stored = """
            {"pinned":true,"addedByNewerServer":{"mode":"kept","flags":[null,false,{"n":9}]}}
            """;
        const string sentinel = """{"pinned":false,"addedByNewerServer":{"mode":"other"}}""";
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("project-options-");
        try
        {
            var path = Path.Combine(root.FullName, "settings.db");
            var key = ProjectConfiguration.SettingKey("project-a");
            var other = ProjectConfiguration.SettingKey("project-b");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSettings([
                ("project.location:project-a", root.CreateSubdirectory("a").FullName), (key, stored),
                ("project.location:project-b", root.CreateSubdirectory("b").FullName), (other, sentinel)
            ]);
            var vm = new MainWindowViewModel(store);
            var window = new Window { Width = 960, Height = 780 };
            try
            {
                var settings = vm.Settings;
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
                var project = vm.Projects.Single(option => option.Id == "project-a");
                settings.SelectedProject = project;
                var view = new ProjectSettingsView { DataContext = settings };
                window.Content = new ScrollViewer { Content = view };
                window.Show();
                Pump(160);
                var pin = view.GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle =>
                    toggle.IsEffectivelyVisible && AutomationProperties.GetName(toggle) is "Pin project" or "置顶项目");
                Require(pin.IsChecked == true && project.Configuration.Pinned && store.ReadSetting(key) == stored,
                    "the mounted project settings show the saved pin without rewriting the settings");
                Click(window, pin);
                using var reopened = new SqliteOrchestrationEngine(path);
                using var after = JsonDocument.Parse(reopened.ReadSetting(key)!);
                Require(pin.IsChecked == false && !project.Configuration.Pinned && !settings.HasProjectSettingsFeedback &&
                    !after.RootElement.GetProperty("pinned").GetBoolean() && reopened.ReadSetting(other) == sentinel,
                    "the native unpin reaches SQLite for the selected project alone");
                using var before = JsonDocument.Parse(stored);
                Require(after.RootElement.TryGetProperty("addedByNewerServer", out var retained) &&
                    JsonElement.DeepEquals(before.RootElement.GetProperty("addedByNewerServer"), retained),
                    "native unpin saved pinned=false but dropped or changed the opaque newer project option");
                Console.WriteLine("Native project settings: unpinned A, preserved its nested unknown option and exact B settings on reopen.");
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
