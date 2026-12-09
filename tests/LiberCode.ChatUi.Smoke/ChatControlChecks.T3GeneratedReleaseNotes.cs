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
}
