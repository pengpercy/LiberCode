using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRemoteWorkspaceEditors()
    {
        const string path = "/work/project";
        Require(!Directory.Exists(path), "the inert remote project fixture is not a real local folder");
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("bound-ssh-fixture", "Fixture", "Bound remote workspace", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true);
        var existing = vm.Projects.Single(project => project.Id == thread.ProjectId);
        vm.Projects[vm.Projects.IndexOf(existing)] = new ProjectOption(thread.ProjectId, "Fixture", "fixture", path,
            configuration: new ProjectConfiguration { RemoteHost = "sol" });
        vm.Settings.InitializeProviderDevices([new ProviderDevice("sol", "Offline SSH alias")]);
        vm.ActiveThread = thread;

        var urls = new List<string>();
        typeof(MainWindowViewModel).GetProperty("RemoteEditorLaunchForFixture", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.SetValue(vm, (Action<string>)urls.Add);
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 700, Height = 650, Content = details };
        window.Show();
        try
        {
            Pump(130);
            var open = details.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, vm.OpenWorkspaceInEditorCommand));
            Click(window, open);
            Require(urls.SequenceEqual(["vscode://vscode-remote/ssh-remote+sol/work/project?windowId=_blank"]),
                "the actual remote workspace action opens the bound alias in VS Code without adding a username");
            Select("Zed");
            Click(window, open);
            Select("IntelliJ IDEA");
            Click(window, open);
            Require(urls.SequenceEqual([
                "vscode://vscode-remote/ssh-remote+sol/work/project?windowId=_blank",
                "zed://ssh/sol/work/project",
                "jetbrains://gateway/ssh/environment?h=sol&launchIde=true&ideHint=IU&projectHint=%2Fwork%2Fproject"
            ]), "all three real remote editor choices use the same registered alias and workspace root");
            vm.Settings.InitializeProviderDevices([]);
            if (OperatingSystem.IsLinux() && File.Exists("/bin/sh"))
            {
                var fixture = Directory.CreateTempSubdirectory("libercode-unbound-editor-");
                try
                {
                    var localPath = fixture.CreateSubdirectory("workspace").FullName;
                    var executable = Path.Combine(fixture.FullName, "zed");
                    var marker = Path.Combine(fixture.FullName, "zed-called");
                    File.WriteAllText(executable, """
                        #!/bin/sh
                        printf '%s\n' "$1" >> "${0%/*}/zed-called"
                        if [ "$1" = "--version" ]; then printf '%s\n' 'Zed 0.200.0'; fi
                        """ + "\n");
                    File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    vm.DetailsEditor = "Zed";
                    typeof(MainWindowViewModel).GetField("_linuxZedExecutable", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .SetValue(vm, executable);
                    var slot = vm.Projects.IndexOf(vm.Projects.Single(project => project.Id == thread.ProjectId));
                    vm.Projects[slot] = new ProjectOption(thread.ProjectId, "Fixture local control", "fixture", localPath);
                    Click(window, open);
                    for (var tick = 0; tick < 60 && !(File.Exists(marker) && File.ReadAllLines(marker).Contains(localPath)); tick++) Pump(20);
                    Require(File.Exists(marker) && File.ReadAllLines(marker).SequenceEqual(new[] { "--version", localPath }),
                        "the real local button invokes only the harmless recording editor for this physical folder");
                    File.Delete(marker);
                    vm.Projects[slot] = new ProjectOption(thread.ProjectId, "Fixture unbound SSH", "fixture", localPath,
                        configuration: new ProjectConfiguration { RemoteHost = "sol" });
                    Require(Directory.Exists(localPath), "the unbound remote path has a matching real local directory");
                    Click(window, open, settleMs: 650);
                    Require(urls.Count == 3 && !File.Exists(marker),
                        "the unbound remote button launches neither a remote URI nor the local editor for the real matching folder");
                }
                finally { fixture.Delete(recursive: true); }
            }
            else
            {
                Click(window, open);
                Require(urls.Count == 3, "removing the binding prevents another remote open");
            }

            void Select(string label)
            {
                var chooser = details.FindControl<Button>("EditorDropdownButton")!;
                var flyout = (Flyout)chooser.Flyout!;
                flyout.ShowAt(chooser);
                Pump(100);
                var item = ((StackPanel)flyout.Content!).Children.OfType<Button>().Single(button => Equals(button.Content, label));
                Require(item.IsEffectivelyVisible && item.IsEnabled, "the named remote editor is a real visible choice");
                item.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(70);
            }
        }
        finally { window.Close(); }
    }
}
