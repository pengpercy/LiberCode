using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTerminalFocus()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            IsRightPanelOpen = true
        };
        var composer = new TextBox { Text = "Inert focus fixture" };
        var drawer = new TerminalDrawer { DataContext = workspace, IsVisible = false };
        var inspector = new RightPanelTabs { DataContext = workspace, Height = 270 };
        var window = new Window
        {
            Width = 700,
            Height = 640,
            Content = new StackPanel { Children = { composer, drawer, inspector } }
        };
        window.Show();
        try
        {
            Pump(130);
            Require(composer.Focus() && composer.IsFocused, "the synthetic composer holds native input focus");
            var drawerCanvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var panelDrawer = inspector.FindControl<TerminalDrawer>("InspectorTerminalView")!;
            var panelCanvas = panelDrawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            Require(drawerCanvas.Session is null && panelCanvas.Session is null && workspace.Terminals.Count == 0,
                "both actual native terminal panes have no bound session or PTY");

            drawer.FocusTerminal();
            Require(composer.IsFocused && !drawerCanvas.IsFocused, "a hidden native pane cannot take focus");
            drawer.IsVisible = true;
            Pump(120);
            drawer.FocusTerminal();
            Require(drawerCanvas.IsFocused && !composer.IsFocused && !panelCanvas.IsFocused,
                "explicit native focus reaches only the visible drawer");

            Require(composer.Focus() && composer.IsFocused, "composer focus can be explicitly regained");
            // Exercise the real right-panel focus observer through bound tab state.
            // Do not invoke SelectInspectorTabCommand, which ensures a session.
            workspace.ActiveRightPanelTab = "Terminal";
            Pump(160);
            Require(panelCanvas.IsFocused && !drawerCanvas.IsFocused && !composer.IsFocused,
                "the real tab focus observer chooses the inspector's native terminal control");
            Require(drawerCanvas.Session is null && panelCanvas.Session is null && workspace.Terminals.Count == 0,
                "visibility and focus operations did not create or attach a terminal session");
        }
        finally { window.Close(); }
    }
}
