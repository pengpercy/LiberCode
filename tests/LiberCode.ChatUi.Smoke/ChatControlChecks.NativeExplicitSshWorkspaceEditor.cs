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

    internal static void NativeBoundSshFileEditor()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string location = "/tmp";
        const string project = "bound-ssh-file-fixture";
        const string host = "sol";
        const string file = "my file.md";
        var fixture = Directory.CreateTempSubdirectory("libercode-ssh-editor-file-");
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.sqlite");
            string threadId, alternateId;
            using (var writer = new SqliteOrchestrationEngine(database))
            {
                threadId = writer.CreateThread(project, "Offline remote workspace", "File editor", Selection).ThreadId;
                alternateId = writer.CreateThread(project, "Offline remote workspace", "Another conversation", Selection).ThreadId;
                writer.WriteSetting("providers.devices", JsonSerializer.Serialize(
                    new List<ProviderDevice> { new(host, "Offline bound alias") }, LiberCodeJsonContext.Default.ListProviderDevice));
                writer.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { RemoteHost = host }.Serialize());
                writer.WriteSetting($"project.location:{project}", location);
            }

            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var inventory = typeof(MainWindowViewModel).GetConstructors(hidden).Single(constructor =>
                constructor.GetParameters() is { Length: 7 } parameters && parameters[^1].Name == "scheduledWorker");
            var vm = (MainWindowViewModel)inventory.Invoke([store, false, null, null, null, null, true]);
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == threadId);
            var urls = new List<string>();
            typeof(MainWindowViewModel).GetProperty("RemoteEditorLaunchForFixture", hidden)!.SetValue(vm, (Action<string>)urls.Add);
            var details = new ThreadDetails { DataContext = vm };
            var window = new Window { Width = 700, Height = 650, Content = details };
            try
            {
                window.Show();
                Pump(130);
                var button = details.FindControl<Button>("RemoteEditorPathButton");
                Require(button is { IsEffectivelyVisible: true, Flyout: Flyout },
                    "the real bound remote Thread Details can open an individual project path");
                var flyout = (Flyout)button!.Flyout!;
                var panel = (StackPanel)flyout.Content!;
                var input = panel.Children.OfType<TextBox>().Single();
                var editors = panel.Children.OfType<ComboBox>().Single();
                var submit = panel.Children.OfType<Button>().Single();
                var type = "file";
                var probes = 0;
                TaskCompletionSource<string>? held = null;
                var stat = typeof(MainWindowViewModel).GetProperty("RemoteEditorMachineForFixture", hidden)!;
                stat.SetValue(vm, (Func<string, ProjectMachine>)(alias =>
                {
                    Require(alias == host, "the read command receives the exact enrolled alias, not a username or URL from the textbox");
                    return new(alias, async (directory, executable, arguments, _, _, token) =>
                    {
                        Require(directory == "~" && executable == "/bin/sh" && arguments is ["-c", var script, "libercode", location, "/tmp/my file.md"] &&
                            script.Contains("pwd -P", StringComparison.Ordinal) && script.Contains("! -L", StringComparison.Ordinal) &&
                            script.Contains("[ -f", StringComparison.Ordinal),
                            "the fake machine receives one constant metadata-only command, with the owned root and path as separate arguments");
                        probes++;
                        var reply = held is { } wait ? await wait.Task.WaitAsync(token) : type;
                        return (0, reply, "");
                    });
                }));

                TryOpen("../outside", 0);
                Require(probes == 0 && urls.Count == 0, "an escaping project path cannot probe remote files or fall back to a local editor");
                flyout.Hide();
                Check(0, "vscode://vscode-remote/ssh-remote+sol/tmp/my%20file.md:1:1");
                Check(1, "cursor://vscode-remote/ssh-remote+sol/tmp/my%20file.md:1:1");
                Check(2, "zed://ssh/sol/tmp/my%20file.md");
                Check(3, "jetbrains://gateway/ssh/environment?h=sol&launchIde=true&ideHint=PY&projectHint=%2Ftmp%2Fmy+file.md");
                type = "directory";
                Check(0, "vscode://vscode-remote/ssh-remote+sol/tmp/my%20file.md?windowId=_blank");

                type = "";
                TryOpen(file, 0);
                Require(probes == 6 && urls.Count == 5, "an unconfirmed file never starts an editor or masquerades as a local path");
                flyout.Hide();

                held = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TryOpen(file, 0);
                Require(probes == 7, "the metadata request is in flight");
                flyout.Hide();
                Click(window, button!);
                Pump(100);
                Require(flyout.IsOpen, "the same remote-path flyout was reopened");
                held.SetResult("file");
                Pump(145);
                Require(urls.Count == 5, "reopening the same flyout cannot admit a result from its previous visit");
                flyout.Hide();

                held = new(TaskCreationOptions.RunContinuationsAsynchronously);
                TryOpen(file, 0);
                Require(probes == 8, "the final metadata request is in flight");
                vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == alternateId);
                held.SetResult("file");
                Pump(175);
                Require(urls.Count == 5, "a delayed result cannot open after switching to a different conversation in the same project");

                void Check(int editor, string expected)
                {
                    var before = urls.Count;
                    TryOpen(file, editor);
                    Require(urls.Count == before + 1 && urls[^1] == expected && !flyout.IsOpen,
                        $"the actual SSH file button launches exactly {expected} after verifying the target kind");
                }

                void TryOpen(string relative, int editor)
                {
                    Click(window, button!);
                    Pump(75);
                    Require(flyout.IsOpen, "the actual SSH project path button opened the editable native flyout");
                    input.Text = relative;
                    editors.SelectedIndex = editor;
                    submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(100);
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
