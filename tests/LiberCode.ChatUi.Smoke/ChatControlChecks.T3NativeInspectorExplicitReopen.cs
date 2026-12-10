using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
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
    }
}
