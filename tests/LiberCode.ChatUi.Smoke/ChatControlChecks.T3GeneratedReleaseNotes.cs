using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Updates;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3GeneratedReleaseNotes()
    {
        const string body = """
            **v1.2.4** · 12 changes from 3 contributors
            ## Highlights
            Link machines (beta).
            ## Fixes
            - First shown fix
            - Second shown fix

            <details>
            <summary>Full changelog</summary>
            - Duplicate folded fixture
            </details>
            """;
        var workspace = UpdateFixture(motion: false);
        SetRelease(workspace, new AvailableUpdate(new Version(1, 2, 4), "v1.2.4", body,
            "https://example.invalid/release", null));
        var card = new AppUpdateCard { DataContext = workspace };
        var window = new Window { Content = card, Width = 400, Height = 600 };
        window.Show();
        try
        {
            Pump(180);
            var notes = card.GetVisualDescendants().OfType<MarkdownBody>().Single();
            var source = notes.SourceText;
            var first = source.IndexOf("First shown fix", StringComparison.Ordinal);
            var second = source.IndexOf("Second shown fix", StringComparison.Ordinal);
            Require(notes.IsEffectivelyVisible && source.Contains("Link machines (beta).", StringComparison.Ordinal) &&
                    first >= 0 && first < second && !source.Contains("Duplicate folded fixture", StringComparison.Ordinal),
                "the real update card shows the generated summary and both fixes in order without the duplicate full list");
        }
        finally { window.Close(); }
    }
    internal static void NativeHtmlReleaseNotes()
    {
        const string html = "<h2>What's Changed</h2><ul><li>Older fix</li><li>Newer fix</li></ul>" +
            "<h2>New Contributors</h2><ul><li>@human made their first contribution</li></ul>" +
            "<h2>Full Changelog</h2>";
        var workspace = UpdateFixture(motion: false);
        SetRelease(workspace, new AvailableUpdate(new Version(1, 2, 3), "v1.2.3", html,
            "https://example.invalid/release", null));
        var card = new AppUpdateCard { DataContext = workspace };
        var window = new Window { Content = card, Width = 400, Height = 600 };
        window.Show();
        try
        {
            Pump(120);
            var rendered = card.GetVisualDescendants().OfType<SelectableTextBlock>().SingleOrDefault(block =>
                block.IsEffectivelyVisible && block.Text == "• Newer fix\n• Older fix");
            Require(rendered is not null, "canonical HTML release notes appear newest first as two plain native items");
            var markdown = card.GetVisualDescendants().OfType<MarkdownBody>().Single();
            Require(!markdown.IsEffectivelyVisible && string.IsNullOrEmpty(markdown.SourceText),
                "the raw HTML does not reach the Markdown renderer");
            Require(!card.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                (block.Text?.Contains("New Contributors", StringComparison.Ordinal) == true ||
                 block.Text?.Contains("@human", StringComparison.Ordinal) == true ||
                 block.Text?.Contains("Full Changelog", StringComparison.Ordinal) == true)),
                "the update card excludes the contributor section and changelog footer");
        }
        finally { window.Close(); }
    }
}
