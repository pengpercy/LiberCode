using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarPointerPress()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("sidebar-pointer-fixture", "Fixture", "Initial row", Selection);
        var next = engine.CreateThread(first.ProjectId, "Fixture", "Second row", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 445, Height = 610, Content = sidebar };
        window.Show();
        try
        {
            Pump(230);
            var target = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.Classes.Contains("threadRow") && button.IsEffectivelyVisible &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == next.ThreadId);
            var origin = target.TranslatePoint(new Point(target.Bounds.Width / 3, target.Bounds.Height / 2), window)
                ?? throw new InvalidOperationException("Unrealized fixture row.");
            var selections = 0;
            workspace.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainWindowViewModel.ActiveThread)) selections++;
            };
            window.MouseMove(origin);
            window.MouseDown(origin, MouseButton.Left);
            window.MouseMove(origin + new Vector(1, 0), RawInputModifiers.LeftMouseButton);
            // A final in-bounds move can arrive with no button flag set before
            // the explicit release. Tiny motions never start an OS drag.
            window.MouseMove(origin + new Vector(2, 0), RawInputModifiers.None);
            Require(workspace.ActiveThread?.ThreadId == first.ThreadId && !target.Classes.Contains("dragging"),
                "the below-threshold press has neither committed selection nor started a drag");
            window.MouseUp(origin + new Vector(2, 0), MouseButton.Left);
            Pump(230);
            Require(workspace.ActiveThread?.ThreadId == next.ThreadId && selections == 1 &&
                    engine.GetThread(first.ThreadId)!.Turns.Count == 0 && engine.GetThread(next.ThreadId)!.Turns.Count == 0,
                "the final pointer release preserves exactly one native click selection without sending");
        }
        finally { window.Close(); }
    }
}
