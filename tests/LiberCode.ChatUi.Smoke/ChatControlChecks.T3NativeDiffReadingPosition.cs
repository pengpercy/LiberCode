using Avalonia;
using Avalonia.Controls;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeDiffReadingPosition()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("diff-reading-fixture", "Fixture", "A", Selection);
        var second = engine.CreateThread(first.ProjectId, "Fixture", "B", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        workspace.SelectInspectorTabCommand.Execute("Diff");
        workspace.InspectorDiffFiles.Clear();
        workspace.InspectorDiffFiles.Add(new DiffFileGroupViewModel(
            new GitFileDiffEntry("M", "fixture.txt", 180, 0,
                Enumerable.Range(1, 180).Select(i => new GitFileDiffLine(i.ToString(), "+", "Synthetic change")).ToArray()),
            expanded: true));

        var window = new Window { Width = 680, Height = 430 };
        window.Show();
        try
        {
            var scroll = Mount();
            scroll.Offset = new Vector(0, 1000);
            Pump(180);
            Require(Math.Abs(scroll.Offset.Y - 1000) < 1, "fixture has enough native diff rows to scroll");

            workspace.ActiveThread = second;
            scroll = Mount();
            Require(scroll.Offset.Y < 1, "a different thread starts at the top of a new native diff inspector");
            scroll.Offset = new Vector(0, 240);
            Pump(180);

            workspace.ActiveThread = first;
            scroll = Mount();
            Require(Math.Abs(scroll.Offset.Y - 1000) < 1, "remount restores the first thread's own native diff reading position");

            workspace.ActiveThread = second;
            scroll = Mount();
            Require(Math.Abs(scroll.Offset.Y - 240) < 1, "remount restores the second position without borrowing the first");
        }
        finally { window.Close(); }

        ScrollViewer Mount()
        {
            var panel = new RightPanelTabs { DataContext = workspace };
            window.Content = panel;
            Pump(220);
            return panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
        }
    }
}
