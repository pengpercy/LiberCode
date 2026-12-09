using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeTerminalFocusTraversal()
    {
        // No working directory or launch plan: both tabs are only display state.
        using var first = new TerminalTab("fixture-first", "First pane", "");
        using var second = new TerminalTab("fixture-second", "Second pane", "");
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveTerminal = first,
            SecondaryTerminal = second,
            IsTerminalSplitHorizontal = true
        };
        var drawer = new TerminalDrawer { DataContext = workspace };
        var outside = new TextBox();
        var window = new Window { Width = 720, Height = 410, Content = new StackPanel { Children = { outside, drawer } } };
        window.Show();
        try
        {
            Pump(80);
            Verify();
            workspace.IsTerminalSplitHorizontal = false;
            workspace.IsTerminalSplitVertical = true;
            Pump(80);
            Verify();
            drawer.IsVisible = false;
            Pump(50);
            Require(outside.Focus() && !FocusPane(1) && outside.IsFocused &&
                workspace.ActiveTerminal == first && workspace.SecondaryTerminal == second && workspace.Terminals.Count == 0,
                "a hidden drawer has no focus route, and traversal never creates or selects another session");
        }
        finally { window.Close(); }

        void Verify()
        {
            Require(outside.Focus(), "focus starts outside the inert native split");
            drawer.FocusTerminal();
            Require(Focused(first), "the existing focus entry reaches the first visible split pane");
            Require(FocusPane(1) && Focused(second), "next moves in display order");
            Require(FocusPane(1) && Focused(first), "next wraps to the first pane");
            Require(FocusPane(-1) && Focused(second), "previous wraps to the last pane");
            Require(FocusPane(-1) && Focused(first), "previous follows reverse display order");
        }

        bool FocusPane(int direction) => (bool)typeof(TerminalDrawer)
            .GetMethod("FocusTerminalPane", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(drawer, [direction])!;

        bool Focused(TerminalTab expected) => drawer.GetVisualDescendants().OfType<TerminalCanvas>()
            .Any(pane => pane.IsEffectivelyVisible && pane.IsFocused && ReferenceEquals(pane.Session, expected));
    }
}
