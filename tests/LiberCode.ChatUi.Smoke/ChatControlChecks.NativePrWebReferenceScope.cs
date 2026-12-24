using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Explicit whole-description binding only; no PR service or link clicks.
    internal static void NativePrWebReferenceScope()
    {
        const string exact = "See [exact docs][guide].\n\n[guide]: https://example.com/docs";
        const string other = "See [different docs][guide].\n\n[guide]: https://example.org/other";
        var detail = new PullRequestDetail(7, "Fixture PR", "OPEN", "https://github.com/acme/repo/pull/7",
            "acme/repo", "fixture-head", "fixture-base", "", 0, 0, 0, exact, null);
        var body = new MarkdownBody
        {
            PullRequestDescription = detail,
            OpenChatLinksExternally = true,
            EnableWebReferenceLinks = true,
        };
        var window = new Window { Width = 700, Height = 400, Content = body };
        var launches = 0;
        ChatBrowserLink.SetLauncher(window, _ => launches++);
        window.Show();
        try
        {
            WaitFor(() => Has("exact docs", "https://example.com/docs"), "exact opted-in PR model body projects ordinary reference");
            var stale = Links().Single(b => AutomationProperties.GetName(b) == "exact docs");
            body.SourceText = other;
            WaitFor(() => !Has("exact docs", "https://example.com/docs") &&
                !Has("different docs", "https://example.org/other") && body.SourceText == other,
                "mismatched whole source must not gain the PR reference route");
            Require(!stale.IsEffectivelyVisible || TopLevel.GetTopLevel(stale) is null,
                "the previous mounted reference label loses its visual ownership");

            body.SourceText = exact;
            WaitFor(() => Has("exact docs", "https://example.com/docs"), "restoring the exact PR model body renders fresh link");
            body.IsStreamingReply = true;
            WaitFor(() => !Has("exact docs", "https://example.com/docs"), "streaming never acquires whole PR reference scope");
            body.IsStreamingReply = false;
            WaitFor(() => Has("exact docs", "https://example.com/docs"), "settled exact PR scope returns");
            body.EnableWebReferenceLinks = false;
            WaitFor(() => !Has("exact docs", "https://example.com/docs"), "no opt-in means no PR reference label");
            body.EnableWebReferenceLinks = true;
            WaitFor(() => Has("exact docs", "https://example.com/docs"), "explicit scope returns");
            body.OpenChatLinksExternally = false;
            WaitFor(() => !Has("exact docs", "https://example.com/docs"), "the existing external-link policy remains required");
            body.OpenChatLinksExternally = true;
            WaitFor(() => Has("exact docs", "https://example.com/docs"), "ordinary PR policy restores");
            body.PullRequestDescription = null;
            body.SourceText = exact;
            WaitFor(() => !Has("exact docs", "https://example.com/docs"), "arbitrary standalone Markdown cannot borrow PR scope");
            body.PullRequestDescription = detail;
            WaitFor(() => Has("exact docs", "https://example.com/docs"), "exact selected model can regain the native label");
            Require(launches == 0 && detail.Body == exact && body.SourceText == exact &&
                !body.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible),
                "all scope changes leave exact raw body and launch count unchanged without introducing file navigation");
            Console.WriteLine("native PR web reference scope accepted: mismatched, streaming, unopted and unowned source refuses reference labels; fresh exact reference restores, no activation");
        }
        finally { window.Close(); }

        Button[] Links() => body.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink")).ToArray();
        bool Has(string label, string target) =>
            Links().Any(button => AutomationProperties.GetName(button) == label && ToolTip.GetTip(button) as string == target);
    }
}
