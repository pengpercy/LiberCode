using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativePullRequestMarkdown()
    {
        const string code = "#14 abcdef2";
        const string body = "Fixes #12 in **abcdef1**.\n\n```text\n" + code + "\n```";
        // No login, URL or repository: the native PR view model cannot fetch an avatar
        // or resolve anything in this synthetic display-only case.
        var pr = new PullRequestItemViewModel(new PullRequestDetail(8, "Fixture", "OPEN", "", "", "", "", "",
            0, 0, 0, body, null));
        var markdown = new MarkdownBody { SourceText = pr.Body, OpenChatLinksExternally = true };
        var window = new Window { Width = 630, Height = 370, Content = markdown };
        window.Show();
        try
        {
            Pump(75);
            var fence = markdown.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(text => text.Classes.Contains("markdownCodeText"));
            var prose = markdown.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(text => !text.Classes.Contains("markdownCodeText"));
            Require(pr.Body == body && markdown.SourceText == body &&
                string.Concat(prose.Inlines!.OfType<Run>().Select(run => run.Text)) == "Fixes #12 in abcdef1.",
                "the PR body remains the exact source while its passive projection shows readable emphasized text");
            Require((fence.Text ?? string.Concat(fence.Inlines!.OfType<Run>().Select(run => run.Text))) == code &&
                !markdown.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("chatWebLink")),
                "fenced issue-like text and commit-like text remain literal and do not become web controls");
        }
        finally { window.Close(); }
    }
}
