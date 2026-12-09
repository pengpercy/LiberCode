using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native Files and Diff surfaces only. There is no workspace-wide F6
    // controller behind this fixture, and a static preview never reads files.
    internal static void T3NativeInspectorFocusBoundaries()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var mainEntry = new TextBox { Text = "synthetic outside entry" };
        var panel = new RightPanelTabs { DataContext = workspace };
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(mainEntry, Dock.Top);
        root.Children.Add(mainEntry);
        root.Children.Add(panel);
        var window = new Window { Width = 770, Height = 640, Content = root };
        window.Show();
        try
        {
            Pump(140);
            Require(mainEntry.Focus(), "the outside synthetic input can initially take focus");
            workspace.SelectInspectorTabCommand.Execute("Files");
            Pump(120);
            var search = panel.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
            Require(mainEntry.IsFocused && search.Focus() && search.IsFocused,
                "showing Files does not steal outside focus; its visible search is a normal native focus target");

            Require(mainEntry.Focus(), "move focus back to the outside input");
            workspace.SelectInspectorTabCommand.Execute("Diff");
            Pump(120);
            var refresh = panel.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, workspace.RefreshDiffFilesCommand));
            Require(mainEntry.IsFocused && !search.IsEffectivelyVisible && !search.Focus() && mainEntry.IsFocused,
                "when Diff is shown the hidden Files search cannot steal focus");
            Require(refresh.IsEffectivelyVisible && refresh.Focus() && refresh.IsFocused,
                "the visible Diff control takes focus without activating its command");

            Require(mainEntry.Focus(), "move focus back without a Diff action");
            workspace.SelectInspectorTabCommand.Execute("Files");
            Pump(120);
            Require(mainEntry.IsFocused && !refresh.IsEffectivelyVisible && !refresh.Focus() && mainEntry.IsFocused,
                "returning to Files does not focus the now-hidden Diff control");
        }
        finally { window.Close(); }
    }
}
