using Avalonia;
using Avalonia.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen PullRequestTimelineTab.browser.test.tsx:240. Synthetic status view
    // only; empty PR author prevents avatar lookup, and no buttons are invoked.
    internal static void T3NativePullRequestReadingPosition()
    {
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveRightPanelTab = "PR",
            ActivePullRequestSubTab = "Activity",
            IsRightPanelOpen = true,
        };
        var window = new Window { Width = 680, Height = 430 };
        window.Show();
        try
        {
            var scroll = Mount("one");
            Write(scroll, 550);

            scroll = Mount("two");
            Require(scroll.Offset.Y < 1, "a similarly numbered PR in another repository starts at the top");
            Write(scroll, 180);

            scroll = Mount("one");
            Require(Math.Abs(scroll.Offset.Y - 550) < 1, "same PR identity restores after remount and DTO refresh");
            workspace.ActivePullRequestSubTab = "Summary";
            Pump(180);
            Require(scroll.Offset.Y < 1, "the summary does not borrow the same PR's activity offset");
            workspace.ActivePullRequestSubTab = "Activity";
            Pump(180);
            Require(Math.Abs(scroll.Offset.Y - 550) < 1, "returning to activity restores its own offset");

            scroll = Mount("two");
            Require(Math.Abs(scroll.Offset.Y - 180) < 1, "other PR keeps its own activity offset");
        }
        finally { window.Close(); }

        ScrollViewer Mount(string repository)
        {
            window.Content = null;
            workspace.SelectedPullRequest = new PullRequestItemViewModel(new PullRequestDetail(
                1, "Synthetic PR", "OPEN", $"https://pr-scroll.invalid/fixture/{repository}/pull/1",
                $"fixture/{repository}", "head", "base", "", 0, 0, 0, "Fixture description", null,
                Comments: Enumerable.Range(1, 65).Select(index =>
                    new PullRequestCommentItem("Local label", $"Synthetic comment {index}", null)).ToArray()));
            var panel = new RightPanelTabs { DataContext = workspace };
            window.Content = panel;
            Pump(220);
            return panel.FindControl<ScrollViewer>("InspectorPullRequestScroll")!;
        }

        static void Write(ScrollViewer scroll, double offset)
        {
            scroll.Offset = new Vector(0, offset);
            Pump(180);
            Require(Math.Abs(scroll.Offset.Y - offset) < 1, "fixture activity has enough rows to scroll");
        }
    }
}
