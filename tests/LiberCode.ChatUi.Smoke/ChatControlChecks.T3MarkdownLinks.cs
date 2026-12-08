using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 markdownLinks.test.ts L46–53, L103–114 and L153–160.
    private static void T3RenderedMarkdownDestinations()
    {
        const string source = "[first](app/(marketing)/page.tsx#L42-L64) " +
            "[Documentation](https://fixture.invalid/docs/(nested)/more) " +
            "[not referenced](/private/unlisted.ts)";
        var known = new InlineFileReference("page.tsx", "app/(marketing)/page.tsx", null, "", "");
        var vm = new ChatTurnViewModel(new ChatTurnRecord("t3-md", "", source, "Offline", "Offline",
            "", Time, [], [known]));
        var markdown = new MarkdownBody { Turn = vm, SourceText = source, OpenChatLinksExternally = true };
        var window = new Window { Width = 1040, Height = 380, Content = markdown };
        var captured = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, captured.Add);
        window.Show();
        try
        {
            Pump(175);
            var file = markdown.GetVisualDescendants().OfType<InlineFileChip>().Single(chip => chip.IsEffectivelyVisible);
            Require(file.File is { FullPath: "app/(marketing)/page.tsx", LineRange: "L42-L64" },
                "balanced file destination still uses only the authorized structured reference and retains its range");
            var link = markdown.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink") &&
                AutomationProperties.GetName(button) == "Documentation");
            Require(captured.Count == 0, "rendering opens no URL");
            Click(window, link);
            Require(captured.Count == 1 && captured[0].Host == "fixture.invalid" &&
                Uri.UnescapeDataString(captured[0].AbsolutePath) == "/docs/(nested)/more",
                "same intercepted route receives the entire balanced HTTP destination without external traffic");
            var visible = ThreadFind.VisibleMarkdown(source, [known]);
            Require(visible.Contains("Documentation", StringComparison.Ordinal) && visible.Contains("not referenced", StringComparison.Ordinal) &&
                !visible.Contains("nested", StringComparison.Ordinal), "search and rendering agree that the URL is not visible prose");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 Markdown destinations: rendered balanced paths, safe referenced-file range, and browser route capture.");
    }
}
