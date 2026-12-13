using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // externalLauncher.test.ts:872: simulated Darwin, empty search path, capture spawn without launching an app.
    internal static void NativeMacWebStorm()
    {
        if (OperatingSystem.IsWindows()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var home = Directory.CreateTempSubdirectory("lc-webstorm-ui-");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        MainWindowViewModel? workspace = null;
        SqliteOrchestrationEngine? store = null;
        Window? window = null;
        try
        {
            var root = home.CreateSubdirectory("workspace with spaces").FullName;
            var file = Path.Combine(root, "file.ts");
            File.WriteAllLines(file, Enumerable.Range(1, 12).Select(i => $"line {i}"));
            var other = Path.Combine(root, "other.ts");
            File.WriteAllText(other, "another file");
            var bundle = home.CreateSubdirectory("Applications/WebStorm 2026.2.app/Contents/MacOS");
            var executable = Path.Combine(bundle.FullName, "webstorm");
            File.WriteAllText(executable, "#!/bin/sh\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            store = new SqliteOrchestrationEngine(Path.Combine(home.FullName, "test.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:local", root);
            var thread = store.CreateThread("local", "Fixture", "File location", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var launches = new List<ProcessStartInfo>();
            var host = typeof(MainWindowViewModel).GetProperty("WebStormHostForFixture", hidden);
            SimulateDarwin();
            var details = new ThreadDetails { DataContext = vm };
            var panel = new RightPanelTabs { DataContext = vm };
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("340,*") };
            Grid.SetColumn(panel, 1);
            content.Children.Add(details);
            content.Children.Add(panel);
            window = new Window { DataContext = vm, Width = 1120, Height = 610, Content = content };
            window.Show();
            var citation = new InlineFileReference("file.ts", file, "L12", "", "ts", Column: 4);
            Open(citation, "line 12");

            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("PATH", home.CreateSubdirectory("empty").FullName);
            var chooser = details.FindControl<Button>("EditorDropdownButton")!;
            var flyout = (Flyout)chooser.Flyout!;
            WaitFor(() => chooser.IsEffectivelyVisible && chooser.Bounds.Width > 0, "the editor chooser is mounted");
            Click(window, chooser);
            WaitFor(() => flyout.IsOpen, "the editor picker opens");
            var option = ((StackPanel)flyout.Content!).Children.OfType<Button>().SingleOrDefault(b => Equals(b.Content, "WebStorm"));
            Require(option is not null, "the local editor chooser must offer the versioned WebStorm bundle");
            WaitFor(() => option!.IsEffectivelyVisible && option.IsEnabled && option.Bounds.Width > 0,
                "the versioned bundle is visible after the real discovery scan");
            Require(host is not null && launches.Count == 0, "discovery only inspects metadata; a recorder owns all launches");
            Require(option!.Focus(), "the actual WebStorm choice accepts focus");
            var popup = TopLevel.GetTopLevel(option!)!;
            popup.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            popup.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Pump(100);
            Require(vm.DetailsEditor == "WebStorm" && !flyout.IsOpen, "the real chooser selects WebStorm");

            Complete(InvokeEditor());
            Require(launches is [var start] && start.FileName == executable && !start.UseShellExecute &&
                start.ArgumentList.SequenceEqual([root, "--line", "12", "--column", "3", file]),
                "the inspector opens the exact versioned bundle at line 12, zero-based column 3, with both paths intact");

            // Key delivery can drain the dispatcher. Hold a real, valid plan before the final ownership check.
            var prepared = new TaskCompletionSource<(ProcessStartInfo Plan, CancellationToken Deadline)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            SimulateDarwin((plan, deadline) =>
            {
                prepared.SetResult((plan, deadline));
                return release.Task;
            });
            var pending = InvokeEditor();
            try
            {
                WaitFor(() => prepared.Task.IsCompleted || pending.IsCompleted, "the second request reaches the owner check");
                Require(prepared.Task.IsCompletedSuccessfully && !pending.IsCompleted && launches.Count == 1,
                    "the second location request is held after successful file and bundle validation");
                var held = prepared.Task.GetAwaiter().GetResult().Plan;
                Require(held.FileName == executable && !held.UseShellExecute &&
                    held.ArgumentList.SequenceEqual([root, "--line", "12", "--column", "3", file]) &&
                    vm.ActiveInspectorFile?.FullPath == file, "the pending plan belongs to the original citation");
                Open(new InlineFileReference("other.ts", other, "L1", "", "ts"), "another file");
                Require(!pending.IsCompleted && launches.Count == 1, "the replacement owns the inspector before release");
            }
            finally { release.TrySetResult(); }
            Complete(pending);
            SimulateDarwin();
            Require(!prepared.Task.GetAwaiter().GetResult().Deadline.IsCancellationRequested &&
                vm.ActiveInspectorFile?.FullPath == other && launches.Count == 1,
                "a changed inspector selection cancels the in-flight launch");
            Open(citation, "line 12");
            File.Move(executable, executable + ".old");
            File.CreateSymbolicLink(executable, executable + ".old");
            Complete(InvokeEditor());
            Require(launches.Count == 1 && vm.DetailsEditor == "WebStorm" && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "a replaced bundle cannot launch or silently redirect the editor choice");

            void SimulateDarwin(Func<ProcessStartInfo, CancellationToken, Task>? preparedPlan = null) =>
                host?.SetValue(vm, (home.FullName, (Action<ProcessStartInfo>)launches.Add, preparedPlan));

            void Open(InlineFileReference source, string text)
            {
                vm.OpenFileInRightPanelCommand.Execute(source);
                WaitFor(() => vm.IsFileViewerVisible && vm.ActiveInspectorFile?.FullPath == source.FullPath &&
                    vm.InspectorFileText.Contains(text, StringComparison.Ordinal), "the inspector loads the exact local source");
            }

            Task InvokeEditor()
            {
                var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
                var menu = title.ContextMenu!;
                menu.Open(title);
                bool IsEditor(MenuItem candidate) => ReferenceEquals(candidate.Command, vm.OpenActiveInspectorFileInEditorCommand);
                WaitFor(() => menu.IsOpen && menu.Items.OfType<MenuItem>().SingleOrDefault(IsEditor) is
                    { IsEffectivelyVisible: true, Bounds.Width: > 0 },
                    "the real Files editor action is visible");
                var item = menu.Items.OfType<MenuItem>().Single(IsEditor);
                Require(item.IsEffectivelyEnabled && ReferenceEquals(item.Command, vm.OpenActiveInspectorFileInEditorCommand),
                    "the title menu is bound to the active file");
                var action = (IAsyncRelayCommand)item.Command!;
                var previous = action.ExecutionTask;
                Require(item.Focus(), "the real editor action accepts focus");
                var menuHost = TopLevel.GetTopLevel(item)!;
                menuHost.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                menuHost.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Require(action.ExecutionTask is not null && !ReferenceEquals(previous, action.ExecutionTask),
                    "Enter starts a fresh editor request through the real title menu");
                return action.ExecutionTask!;
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", previousHome);
            Environment.SetEnvironmentVariable("PATH", previousPath);
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            store?.Dispose();
            home.Delete(recursive: true);
        }

        static void Complete(Task task)
        {
            WaitFor(() => task.IsCompleted, "the bounded local editor check finishes");
            task.GetAwaiter().GetResult();
        }

        static void WaitFor(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 300 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
