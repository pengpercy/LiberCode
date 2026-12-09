using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarRefreshFocus()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("sidebar-focus-fixture", "Fixture", "Synthetic first row", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var outside = new TextBox { Text = "Separate unsent text", Width = 310, Height = 46 };
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("320,*") };
        layout.Children.Add(sidebar);
        layout.Children.Add(outside);
        Grid.SetColumn(outside, 1);
        var window = new Window { Width = 760, Height = 570, Content = layout };
        window.Show();
        try
        {
            Pump(225);
            var firstRow = Row(first.ThreadId);
            Require(firstRow.Focus(NavigationMethod.Tab) && firstRow.IsFocused,
                "a synthetic native tab-navigation focus can land on the existing row");
            var outsidePoint = Center(outside, window);
            window.MouseMove(outsidePoint);
            window.MouseDown(outsidePoint, MouseButton.Left);
            window.MouseUp(outsidePoint, MouseButton.Left);
            Pump(85);
            Require(outside.IsFocused && !firstRow.IsFocused, "pointer focus has left the native sidebar");

            var inserted = first with { ThreadId = "synthetic-sidebar-new-row", Title = "Synthetic second row" };
            workspace.Threads.Add(inserted);
            typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, [false]);
            Pump(180);
            Require(Row(inserted.ThreadId).IsEffectivelyVisible && outside.IsFocused &&
                    outside.Text == "Separate unsent text" && workspace.ActiveThread?.ThreadId == first.ThreadId &&
                    engine.GetThread(first.ThreadId)!.Turns.Count == 0,
                "sidebar list refresh does not steal focus, mutate the independent editor, or activate the added row");
        }
        finally { window.Close(); }

        Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
            button.Classes.Contains("threadRow") && button.IsEffectivelyVisible &&
            button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
    }
}
