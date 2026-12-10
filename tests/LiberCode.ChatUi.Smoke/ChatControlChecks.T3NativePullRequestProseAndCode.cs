using System.Reflection;
using Avalonia.Automation;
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
    // T3 pullRequestMarkdown.test.ts:145,153,160,167,335,344, native
    // visibility/copy subset. No link, copy command, or avatar request runs.
    internal static void T3NativePullRequestProseAndCode()
    {
        const string raw = "<img width=\"10\" src=\"https://fixture.invalid/literal.png\" />";
        const string inCode = "https://fixture.invalid/code.mp4";
        const string ordinary = "https://fixture.invalid/ordinary";
        const string after = "https://fixture.invalid/after.mp4";
        const string content = ordinary + "\n\n[Open report](https://fixture.invalid/report?file=demo.mp4)\n\n"
            + "See [recording](https://fixture.invalid/inline.mp4) for context.\n\n"
            + raw + "\n\n```\r\n" + inCode + "\r\n```\r\n\r\n" + after;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true)
        {
            ActiveRightPanelTab = "PR",
            IsRightPanelOpen = true,
            SelectedPullRequest = new PullRequestItemViewModel(new PullRequestDetail(
                1, "Synthetic pull request", "OPEN", "", "fixture/catalog", "head", "base",
                "", 0, 0, 0, content, null)),
        };
        var inspector = new RightPanelTabs { DataContext = workspace };
        var window = new Window { Width = 800, Height = 900, Content = inspector };
        window.Show();
        try
        {
            Pump(120);
            var markdown = inspector.GetVisualDescendants().OfType<MarkdownBody>()
                .Single(control => control.IsEffectivelyVisible && control.SourceText == content);
            var links = markdown.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Classes.Contains("chatWebLink"))
                .Select(AutomationProperties.GetName).ToArray();
            Require(links.SequenceEqual(new[] { ordinary, "Open report", "recording", after }),
                "ordinary links stay links; HTML attributes and fenced media examples remain inert");

            var blocks = markdown.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            Require(blocks.Any(block => block.Inlines is { } runs &&
                    string.Concat(runs.OfType<Run>().Select(run => run.Text)) == raw),
                "the image tag remains literal PR prose");
            var code = blocks.Single(block => block.Classes.Contains("markdownCodeText"));
            code.SelectAll();
            var copy = typeof(FindTextBlock).GetMethod("CopyText", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(copy?.Invoke(code, null) is string copied && copied == inCode,
                "CRLF closure leaves the exact media example in selectable code");
        }
        finally { window.Close(); }
    }
}
