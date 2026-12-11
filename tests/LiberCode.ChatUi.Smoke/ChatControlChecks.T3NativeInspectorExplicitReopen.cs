using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using System.Reflection;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeInspectorExplicitReopen()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("explicit-reopen-fixture", "Fixture", "Fixture thread", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread,
            IsRightPanelOpen = true,
            ComposerText = "Unsent draft"
        };
        var panel = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 680, Height = 470, Content = panel };
        window.Show();
        try
        {
            Pump(140);
            var launcher = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("launcher-row") &&
                Equals(button.CommandParameter, "Files"));
            // Invoke only the bound view-selection command. This static preview
            // can populate synthetic row labels but never enumerates a checkout.
            var open = launcher.Command ?? throw new InvalidOperationException("Files launcher has no command.");
            open.Execute(launcher.CommandParameter);
            open.Execute(launcher.CommandParameter);
            Pump(125);
            var files = workspace.InspectorTabs.Single(tab => tab.Id == "Files");
            Require(files.IsSelected && workspace.IsFilesTab && workspace.IsFileTreeVisible,
                "explicit Files launcher visits the actual native tab once");

            // The second surface is a passive tab-state change; do not invoke a
            // file, refresh, browser, terminal, or diff collection command.
            workspace.ActiveRightPanelTab = "Diff";
            Pump(100);
            var diff = workspace.InspectorTabs.Single(tab => tab.Id == "Diff");
            workspace.CloseInspectorTabCommand.Execute(diff);
            Require(workspace.InspectorTabs.Count == 1 && workspace.IsFilesTab,
                "closing the selected native diff returns to its existing sibling");
            workspace.CloseInspectorTabCommand.Execute(files);
            Require(!workspace.IsRightPanelOpen && workspace.InspectorTabs.Count == 0,
                "the native inspector has no active entry after closing its final tab");

            open.Execute("Files");
            Pump(125);
            Require(workspace.IsRightPanelOpen && workspace.InspectorTabs.Single(tab => tab.Id == "Files").IsSelected &&
                workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0 &&
                workspace.ComposerText == "Unsent draft" && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "explicit reopen creates just the Files surface, not a file handle or outgoing action");
        }
        finally { window.Close(); }
        VerifyOrdinaryClosedInspectorHistory();
    }

    private static void VerifyOrdinaryClosedInspectorHistory()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-closed-inspector-");
        try
        {
            var database = Path.Combine(fixture.FullName, "closed-inspector.db");
            const string project = "closed-inspector-fixture";
            string ownerId, otherId;
            using (var first = new SqliteOrchestrationEngine(database))
            {
                first.WriteSetting($"project.location:{project}", fixture.FullName);
                var owner = first.CreateThread(project, "Fixture", "Original thread", Selection);
                var other = first.CreateThread(project, "Fixture", "Other thread", Selection);
                (ownerId, otherId) = (owner.ThreadId, other.ThreadId);
                var vm = new MainWindowViewModel(first) { ActiveThread = owner };
                try
                {
                    vm.SelectInspectorTabCommand.Execute("Files");
                    vm.CloseInspectorTabCommand.Execute(vm.InspectorTabs.Single(tab => tab.Id == "Files"));
                    vm.SelectInspectorTabCommand.Execute("Preview");
                    vm.PreviewAddress = "https://example.invalid/private-draft";
                    vm.CloseInspectorTabCommand.Execute(vm.InspectorTabs.Single(tab => tab.Id == "Preview"));
                }
                finally { Close(vm); }
            }

            using (var second = new SqliteOrchestrationEngine(database))
            {
                var vm = new MainWindowViewModel(second) { ActiveThread = second.GetThread(otherId) };
                var panel = new RightPanelTabs { DataContext = vm };
                var window = new Window { Width = 700, Height = 610, Content = panel };
                window.Show();
                try
                {
                    Pump(100);
                    var reopen = panel.FindControl<Button>("ReopenClosedInspectorTabButton");
                    Require(reopen is not null, "The inspector launcher offers to reopen the last closed ordinary panel.");
                    Require(!reopen!.IsEffectivelyVisible, "A different conversation cannot reopen the original panel.");
                    vm.ActiveThread = second.GetThread(ownerId);
                    Pump(100);
                    Require(reopen.IsEffectivelyVisible && reopen.IsEnabled,
                        "Reopening the database restores the original ordinary panel, not the later browser tab.");
                    reopen.Command!.Execute(reopen.CommandParameter);
                    Pump(100);
                    Require(vm.IsRightPanelOpen && vm.IsFilesTab && vm.InspectorTabs.Single().Id == "Files" &&
                        vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                        "The real reopen command restores just the original Files surface.");
                    Require(!reopen.IsEffectivelyVisible &&
                        second.ReadSetting("desktop.closed-inspector-tab") == "" &&
                        second.GetThread(ownerId)!.Turns.Count == 0 && second.GetThread(otherId)!.Turns.Count == 0,
                        "Reopening consumes the durable entry without dispatching or sharing preview metadata.");
                }
                finally
                {
                    window.Close();
                    Close(vm);
                }
            }

        }
        finally { fixture.Delete(recursive: true); }

        static void Close(MainWindowViewModel vm) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
    }
}
