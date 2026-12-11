using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeExplicitSshWorkspaceEditor()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string location = "/work/project";
        const string target = "admin-user@server";
        const string project = "explicit-ssh-login-fixture";
        Require(!Directory.Exists(location), "the frozen workspace path cannot open a real local folder");
        var fixture = Directory.CreateTempSubdirectory("libercode-explicit-ssh-login-");
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.sqlite");
            string threadId;
            using (var writer = new SqliteOrchestrationEngine(database))
            {
                threadId = writer.CreateThread(project, "Offline explicit SSH workspace", target, Selection).ThreadId;
                // Native enrollment persists the two login components in one validated user@alias field.
                writer.WriteSetting("providers.devices", JsonSerializer.Serialize(
                    new List<ProviderDevice> { new(target, "Offline explicit login") },
                    LiberCodeJsonContext.Default.ListProviderDevice));
                writer.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { RemoteHost = target }.Serialize());
                writer.WriteSetting($"project.location:{project}", location);
            }

            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            // The normal desktop constructor probes every checkout over SSH; a static preview
            // deliberately ignores SQLite. Use the production inventory-only worker constructor
            // to load the saved device and project without probing, then exercise the real view.
            var loadInventory = typeof(MainWindowViewModel).GetConstructors(hidden).Single(constructor =>
                constructor.GetParameters() is { Length: 7 } parameters && parameters[^1].Name == "scheduledWorker");
            var vm = (MainWindowViewModel)loadInventory.Invoke([store, false, null, null, null, null, true]);
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == threadId);
            var urls = new List<string>();
            var launcher = typeof(MainWindowViewModel).GetProperty("RemoteEditorLaunchForFixture", hidden)
                ?? throw new InvalidOperationException("the editor launch observation seam must exist on both code versions");
            launcher.SetValue(vm, (Action<string>)urls.Add);
            var details = new ThreadDetails { DataContext = vm };
            var window = new Window { Width = 700, Height = 650, Content = details };
            try
            {
                Require(vm.Settings.ProviderDevices.Count(device => device.Host == target) == 1,
                    "the production inventory loader restores the exact registered SSH login from the saved device catalog");
                var savedProject = vm.Projects.SingleOrDefault(option => option.Id == project);
                Require(savedProject is { IsRemote: true } && savedProject.Configuration.RemoteHost == target &&
                    savedProject.Location == location && vm.ActiveThread?.ProjectId == savedProject.Id,
                    "the production inventory loader restores the remote project path and binds the real selected conversation");
                window.Show();
                Pump(130);
                var open = details.GetVisualDescendants().OfType<Button>()
                    .Single(button => ReferenceEquals(button.Command, vm.OpenWorkspaceInEditorCommand));
                Click(window, open);
                Choose("Zed");
                Click(window, open);
                Require(urls.SequenceEqual([
                    "vscode://vscode-remote/ssh-remote+admin-user%40server/work/project?windowId=_blank",
                    "zed://ssh/admin-user@server/work/project"
                ]), "VS Code and Zed keep the saved SSH username exactly once");

                Choose("IntelliJ IDEA");
                Click(window, open);
                const string idea = "jetbrains://gateway/ssh/environment?h=server&launchIde=true&ideHint=IU&projectHint=%2Fwork%2Fproject&u=admin-user";
                Require(urls.Count == 3 && urls[2] == idea,
                    $"the real IntelliJ action sends distinct alias and login parameters; observed {urls.LastOrDefault() ?? "none"}");

                void Choose(string label)
                {
                    var chooser = details.FindControl<Button>("EditorDropdownButton")!;
                    var flyout = (Flyout)chooser.Flyout!;
                    flyout.ShowAt(chooser);
                    Pump(100);
                    var item = ((StackPanel)flyout.Content!).Children.OfType<Button>().Single(button => Equals(button.Content, label));
                    Require(item.IsEffectivelyVisible && item.IsEnabled, "the named editor is visible in the actual remote chooser");
                    item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(70);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseScheduledWorkerOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
