using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3PanelTerminalFocusOnClose()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            IsRightPanelOpen = true
        };
        var composer = new TextBox();
        var inspector = new RightPanelTabs { DataContext = workspace, Height = 270 };
        var window = new Window
        {
            Width = 700,
            Height = 420,
            Content = new StackPanel { Children = { composer, inspector } }
        };
        window.Show();
        try
        {
            var panel = inspector.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var canvas = panel.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;

            // Bind panel metadata directly; the feature's open-terminal command creates a session.
            workspace.ActiveRightPanelTab = "Terminal";
            Pump(120);
            workspace.ActiveRightPanelTab = "Diff";
            workspace.ActiveRightPanelTab = "Terminal";
            Pump(120);
            Require(composer.Focus(), "the inert composer can take focus before closing an inactive tab");
            workspace.CloseInspectorTabCommand.Execute(workspace.InspectorTabs.Single(tab => tab.Id == "Diff"));
            Pump(120);
            Require(composer.IsFocused && !canvas.IsFocused && workspace.ActiveRightPanelTab == "Terminal",
                "closing an inactive diff neither changes the active terminal nor steals focus");

            workspace.ActiveRightPanelTab = "Diff";
            Require(composer.Focus(), "the inert composer can take focus with Diff active");
            workspace.CloseInspectorTabCommand.Execute(workspace.InspectorTabs.Single(tab => tab.Id == "Diff"));
            Pump(120);
            Require(workspace.ActiveRightPanelTab == "Terminal" && canvas.IsFocused && !composer.IsFocused,
                "closing the active diff returns to the remaining visible terminal and restores focus");
            Require(canvas.Session is null && workspace.Terminals.Count == 0,
                "focus and tab operations have not created or attached a session");
        }
        finally { window.Close(); }
    }
}
