using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarInPlaceReveal()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("sidebar-reveal-fixture", "Fixture", "Initial fixture row", Selection);
        for (var i = 0; i < 20; i++)
            engine.CreateThread(first.ProjectId, "Fixture", $"Passive fixture row {i}", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 450, Height = 480, Content = sidebar };
        window.Show();
        try
        {
            Pump(250);
            var scroll = Rows().First().FindAncestorOfType<ScrollViewer>()!;
            Require(scroll.ScrollBarMaximum.Y > 145, "the actual fixture list can scroll away from its origin");
            scroll.Offset = new Vector(0, 125);
            Pump(110);
            var before = scroll.Offset.Y;
            Require(before > 100, "the sidebar begins at a nonzero transient scroll position");

            var selected = Rows().First(row => row.DataContext is ThreadRow data &&
                data.Thread.ThreadId != first.ThreadId && row.TranslatePoint(default, scroll) is { Y: > 20 } p &&
                p.Y + row.Bounds.Height < scroll.Viewport.Height - 20);
            var id = ((ThreadRow)selected.DataContext!).Thread.ThreadId;
            Click(window, selected, settleMs: 295);
            Require(workspace.ActiveThread?.ThreadId == id &&
                    engine.GetThread(id)!.Turns.Count == 0,
                "opening an already visible canned row changes selection without sending");
            Near(scroll.Offset.Y, before, "opening the visible row retains the sidebar scroll position");
        }
        finally { window.Close(); }

        IEnumerable<Button> Rows() => sidebar.GetVisualDescendants().OfType<Button>().Where(button =>
            button.Classes.Contains("threadRow") && button.IsEffectivelyVisible && button.DataContext is ThreadRow);
    }
}
