using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 PullRequestMarkdown.browser.test.tsx:44. Plain synthetic content only:
    // inspect the actual PR inspector's Markdown bindings without invoking a command.
    internal static void T3NativePullRequestMarkdownLineBreaks()
    {
        const string description = "first line\nsecond line";
        const string comment = "comment first\ncomment second";
        var detail = new PullRequestDetail(1, "Fixture pull request", "OPEN", "", "fixture/repository",
            "fixture-head", "fixture-base", "Fixture", 0, 0, 0, description, null,
            Comments: [new PullRequestCommentItem("Fixture", comment, null)]);
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveRightPanelTab = "PR",
            IsRightPanelOpen = true,
            SelectedPullRequest = new PullRequestItemViewModel(detail),
        };
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 730, Height = 880, Content = inspector };
        window.Show();
        try
        {
            Pump(100);
            AssertRendered(description);
            AssertRendered(comment);

            workspace.ActivePullRequestSubTab = "Activity";
            Pump(70);
            AssertRendered(comment);
        }
        finally { window.Close(); }

        void AssertRendered(string source)
        {
            var rendered = inspector.GetVisualDescendants().OfType<MarkdownBody>()
                .Where(body => body.IsEffectivelyVisible && body.SourceText == source)
                .SelectMany(body => body.GetVisualDescendants().OfType<FindTextBlock>())
                .Where(block => block.IsEffectivelyVisible).ToArray();
            Require(rendered.Length == 1 &&
                string.Concat(rendered[0].Inlines!.OfType<Run>().Select(run => run.Text)) == source,
                "the actual PR Markdown paragraph preserves one authored newline");
        }
    }
}
