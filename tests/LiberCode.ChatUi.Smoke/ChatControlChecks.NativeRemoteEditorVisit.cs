using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Only the native retained form's ownership guard is exercised. The test
    // never creates a remote machine or issues a metadata or launch command.
    internal static void NativeRemoteEditorVisit()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-editor-visit";
        const string host = "fixture";
        var temp = Directory.CreateTempSubdirectory("libercode-editor-visit-");
        try
        {
            var path = Path.Combine(temp.FullName, "fixture.sqlite");
            string threadId;
            using (var seed = new SqliteOrchestrationEngine(path))
            {
                threadId = seed.CreateThread(project, "Fixture", "Editor", Selection).ThreadId;
                seed.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { RemoteHost = host }.Serialize());
                seed.WriteSetting("project.location:" + project, "/fixture");
                seed.WriteSetting("providers.devices", JsonSerializer.Serialize(new List<ProviderDevice> { new(host, "Fixture") },
                    LiberCodeJsonContext.Default.ListProviderDevice));
            }

            // Inventory-only loading avoids any connection or project probe.
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var owner = typeof(MainWindowViewModel);
            var inventory = owner.GetConstructors(hidden).Single(c =>
                c.GetParameters() is { Length: 7 } parameters && parameters[^1].Name == "scheduledWorker");
            var vm = (MainWindowViewModel)inventory.Invoke([store, false, null, null, null, null, true]);
            var admissions = 0;
            var launches = 0;
            owner.GetProperty("RemoteEditorLaunchForFixture", hidden)!.SetValue(vm, (Action<string>)(_ => launches++));
            owner.GetProperty("RemoteEditorMachineForFixture", hidden)!.SetValue(vm, (Func<string, ProjectMachine>)(_ =>
            {
                admissions++;
                // The host mismatch terminates even a fresh request immediately,
                // before path resolution, a probe or an editor invocation.
                return ProjectMachine.Local;
            }));
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == threadId);
            var details = new ThreadDetails { DataContext = vm };
            var window = new Window { Width = 720, Height = 660, Content = details };
            try
            {
                window.Show();
                Pump(150);
                var opener = details.FindControl<Button>("RemoteEditorPathButton")!;
                var flyout = (Flyout)opener.Flyout!;
                var form = (StackPanel)flyout.Content!;
                var input = form.Children.OfType<TextBox>().Single();
                var choices = form.Children.OfType<ComboBox>().Single();
                var submit = form.Children.OfType<Button>().Single();
                var preference = vm.DetailsEditorLabel;
                var original = vm.Settings.ProviderDevices.Single(device => device.Host == host);
                Open();
                input.Text = "sample.md";
                choices.SelectedIndex = 2;
                vm.Settings.InitializeProviderDevices([new ProviderDevice(original.Host, original.Label)]);
                var replacement = vm.Settings.ProviderDevices.Single(device => device.Host == host);
                Require(original == replacement && !ReferenceEquals(original, replacement) && vm.IsDetailsRemoteEditor &&
                    flyout.IsOpen && input.Text == "sample.md" && submit.IsEffectivelyVisible && submit.IsEffectivelyEnabled,
                    "the original form remains mounted after replacement of an equal-looking device");
                Submit();
                Require(admissions == 0 && launches == 0,
                    $"revoked editor form must stop before machine admission (admissions={admissions}, launches={launches})");
                Require(vm.DetailsEditorLabel == preference, "a stale click cannot change the favorite editor");

                Open();
                Require(string.IsNullOrEmpty(input.Text), "an owner change resets the reused path field");
                input.Text = "fresh.md";
                choices.SelectedIndex = 0;
                Submit();
                Require(admissions == 1 && launches == 0 && input.Text == "fresh.md" && vm.DetailsEditorLabel == preference,
                    "the new owner reaches only the local test guard without opening an editor or changing preference");

                void Open()
                {
                    if (flyout.IsOpen) { flyout.Hide(); Pump(80); }
                    Click(window, opener);
                    Require(flyout.IsOpen && submit.IsEffectivelyEnabled, "the actual editor form opens");
                }

                void Submit()
                {
                    submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(120);
                }
            }
            finally
            {
                window.Close();
                owner.GetMethod("CloseScheduledWorkerOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
