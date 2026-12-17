using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrSummaryCommentExcerpts(bool dark)
    {
        const string firstBody = "<!-- hidden -->\n> [!WARNING]\n**Guard** [this](https://example.com).";
        const string secondBody = "<a href=\"https://example.com\"><img src=\"badge.svg\" /></a>\n" +
            "<strong>Tasks keep the wrong computer</strong>";
        const string firstCaption = "Guard this.";
        const string secondCaption = "Tasks keep the wrong computer";
        var first = new PullRequestCommentItem("First fixture", firstBody, DateTimeOffset.UnixEpoch.AddDays(2));
        var second = new PullRequestCommentItem("Second fixture", secondBody, DateTimeOffset.UnixEpoch.AddDays(1));
        // Empty PR author and URL: this seeded static view has no avatar request,
        // repository service, invocation of a link, or asset connection.
        var detail = new PullRequestDetail(1, "Offline PR summary", "OPEN", "", "fixture/repository",
            "fixture-head", "fixture-base", "", 0, 0, 0, "Fixture description", null, Comments: [first, second]);
        var pr = new PullRequestItemViewModel(detail);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveRightPanelTab = "PR",
            ActivePullRequestSubTab = "Summary",
            IsRightPanelOpen = true,
            SelectedPullRequest = pr
        };
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window
        {
            Width = 780, Height = 1050, Content = inspector,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        window.Show();
        window.Activate();
        try
        {
            WaitFor(() => workspace.IsPrSummarySubTab && VisibleBody(first) && VisibleBody(second),
                "the native selected PR Summary shows both exact original comment bodies");
            OpenTab("Activity");
            WaitFor(() => workspace.IsPrActivitySubTab && VisibleBody(first) && VisibleBody(second),
                "the actual Activity tab retains both complete recorded bodies");
            OpenTab("Summary");
            WaitFor(() => workspace.IsPrSummarySubTab && VisibleBody(first) && VisibleBody(second),
                "returning to the native Summary keeps the original comments visible");

            Console.WriteLine("W1092 native preflight: the same offline PR mounts both exact original comments in Summary and Activity.");
            Require(Disclosures().Length == 2,
                "W1092 red: each mounted Summary comment needs its own excerpt disclosure button.");

            ClickDisclosure(0);
            WaitFor(() => HasButtonLabel(0, firstCaption) && !MountedBody(first) && VisibleBody(second),
                "first collapse displays the exact inert alert excerpt, unmounts its rich body, and preserves the second row");
            ClickDisclosure(1);
            WaitFor(() => HasButtonLabel(0, firstCaption) && HasButtonLabel(1, secondCaption) &&
                !MountedBody(first) && !MountedBody(second),
                "second collapse displays the exact inert image-free HTML excerpt without either rich comment body");
            OpenTab("Activity");
            WaitFor(() => workspace.IsPrActivitySubTab && VisibleBody(first) && VisibleBody(second) &&
                Disclosures().Length == 0, "actual Activity is unaffected by two Summary collapse toggles");
            OpenTab("Summary");
            WaitFor(() => workspace.IsPrSummarySubTab && HasButtonLabel(0, firstCaption) &&
                HasButtonLabel(1, secondCaption) && !MountedBody(first) && !MountedBody(second),
                "each remembered collapse is scoped to the selected exact PR Summary");
            ClickDisclosure(0);
            WaitFor(() => VisibleBody(first) && !MountedBody(second) && HasButtonLabel(1, secondCaption),
                "clicking the first compact excerpt restores just its exact original rich comment");
            ClickDisclosure(1);
            WaitFor(() => VisibleBody(first) && VisibleBody(second),
                "clicking the second compact excerpt restores both exact originals");
            Require(ReferenceEquals(workspace.SelectedPullRequest, pr) &&
                detail.Comments is [{ Body: firstBody }, { Body: secondBody }],
                "disclosure and tab changes preserve selected PR and stored comment source");
            Console.WriteLine("W1092 native PR Summary: both exact plain excerpts, independently restored originals, Activity unchanged.");

            bool VisibleBody(PullRequestCommentItem comment) => CommentBodies(comment).Any(body => body.IsEffectivelyVisible);
            bool MountedBody(PullRequestCommentItem comment) => CommentBodies(comment).Any();
            IEnumerable<MarkdownBody> CommentBodies(PullRequestCommentItem comment) =>
                inspector.GetVisualDescendants().OfType<MarkdownBody>().Where(body =>
                    body.IsAttachedToVisualTree() && ReferenceEquals(body.DataContext, comment) &&
                    body.SourceText == comment.Body);

            Button[] Disclosures() => inspector.GetVisualDescendants().OfType<Button>().Where(b =>
                b.IsEffectivelyVisible && b.Name == "PrSummaryCommentDisclosure").ToArray();

            bool HasButtonLabel(int index, string label) => Disclosures().ElementAtOrDefault(index) is { } button &&
                (button.Content is string text && text == label ||
                 button.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible && block.Text == label));

            bool HitReady(Button button) => window.IsActive && button.IsEffectivelyVisible &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));

            void ClickDisclosure(int index)
            {
                WaitFor(() => Disclosures().ElementAtOrDefault(index) is { } button && HitReady(button),
                    "the specific native Summary row disclosure is physically hittable");
                Click(window, Disclosures()[index]);
            }

            void OpenTab(string key)
            {
                var button = inspector.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.CommandParameter is string value && value == key &&
                    ReferenceEquals(b.Command, workspace.SelectPullRequestSubTabCommand));
                WaitFor(() => HitReady(button), "the real PR sub-tab button is physically hittable");
                Click(window, button);
            }
        }
        finally { window.Close(); }
    }
}
