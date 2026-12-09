using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTerminalHiddenProjection()
    {
        var store = new InMemoryOrchestrationEngine();
        var workspace = new MainWindowViewModel(store, staticPreview: true);
        // A null working directory creates only an inert in-memory screen; it
        // cannot start a PTY. No input, command, or clipboard path is exercised.
        using var tab = new TerminalTab("terminal-display-fixture", "Synthetic terminal", "initial line");
        workspace.ActiveTerminal = tab;
        var drawer = new TerminalDrawer { DataContext = workspace, DrawerHeight = 240 };
        var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
        var window = new Window { Width = 640, Height = 470, Content = drawer };
        window.Show();
        try
        {
            Pump(100);
            var grid = tab.ScreenBuffer.GetSnapshot(0);
            Require(ReferenceEquals(canvas.Session, tab) && canvas.IsEffectivelyVisible,
                "the original mounted drawer binds only the inert terminal fixture");
            drawer.IsVisible = false;
            Pump(50);
            tab.ScreenBuffer.FeedText("late fixture\r\n");
            Require(ReferenceEquals(canvas.Session, tab) && !canvas.IsEffectivelyVisible,
                "hiding the drawer preserves the same screen owner while passive output advances");
            drawer.IsVisible = true;
            Pump(100);
            var reopened = tab.ScreenBuffer.GetSnapshot(0);
            Require(ReferenceEquals(canvas.Session, tab) && canvas.IsEffectivelyVisible &&
                reopened.Columns == grid.Columns && reopened.Rows == grid.Rows &&
                tab.ScreenBuffer.ExtractText(0, 0, 0, 11, 0) == "initial line" &&
                tab.ScreenBuffer.ExtractText(1, 0, 1, 11, 0) == "late fixture",
                "showing the existing drawer retains its grid and both rows without replay or reset");
        }
        finally { window.Close(); }
    }
}
