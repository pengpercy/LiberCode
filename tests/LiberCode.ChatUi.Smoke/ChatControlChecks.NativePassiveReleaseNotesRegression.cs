using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Updates;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePassiveReleaseNotesRegression()
    {
        // Run the existing two unchanged real-card notes tests separately
        // from the update-popup interaction/package selector. The latter
        // requires a focusable update-preference checkbox, intentionally
        // disabled in this offline validation process.
        T3GeneratedReleaseNotes();
        NativeHtmlReleaseNotes();

        const string raw = "- feat: one\n- fix: two\n**Full Changelog**: https://github.com/pingdotgg/t3code/compare/old...new";
        const string html = "<h2>What's Changed</h2><ul><li>Older fix</li><li>Newer fix</li></ul>" +
            "<h2>New Contributors</h2><ul><li>@human made their first contribution</li></ul>" +
            "<h2>Full Changelog</h2>";
        const string generated = """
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
        const string generatedVisible = """
            **v1.2.4** · 12 changes from 3 contributors
            ## Highlights
            Link machines (beta).
            ## Fixes
            - First shown fix
            - Second shown fix
            """;
        const string manual = "## Ordinary Markdown\n- First note\n- Second note";
        var workspace = UpdateFixture(motion: false);
        var offer = new AvailableUpdate(new Version(1, 2, 4), "v1.2.4", raw, "https://example.invalid/release", null);
        SetRelease(workspace, offer);
        var card = new AppUpdateCard { DataContext = workspace };
        var window = new Window { Content = card, Width = 400, Height = 600 };
        window.Show(); window.Activate();
        try
        {
            Pump(180);
            var pending = typeof(MainWindowViewModel).GetField("_pendingUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var notify = typeof(MainWindowViewModel).GetMethod("NotifyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var markdown = card.GetVisualDescendants().OfType<MarkdownBody>().Single();
            SelectableTextBlock? Plain() => card.GetVisualDescendants().OfType<SelectableTextBlock>().SingleOrDefault(x =>
                x.GetType() == typeof(SelectableTextBlock) && x.IsEffectivelyVisible && x.Bounds.Height > 0);
            TextBlock? Count() => card.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(x =>
                x.Name == "RawReleaseNotesCount" && x.IsEffectivelyVisible && x.Bounds.Height > 0);
            bool InertOwner(AvailableUpdate selected, string source) => ReferenceEquals(pending.GetValue(workspace), selected) &&
                selected.ReleaseNotes == source && selected.MatchedAsset is null &&
                workspace.AvailableUpdateVersion == selected.TagName && workspace.UpdateHasNotes &&
                !workspace.UpdateCanCheck && !workspace.UpdateCanDownload && !workspace.UpdateCanOpenDownload &&
                !workspace.UpdateCanOpenRelease && !workspace.IsInstallingAppUpdate && !workspace.CanChangeAutomaticUpdatePreference;
            bool RawVisible() => Plain()?.Text == "• fix: two\n• feat: one" &&
                Count()?.Text is "Changes: 2" or "更改：2" &&
                !markdown.IsEffectivelyVisible && string.IsNullOrEmpty(markdown.SourceText);
            bool MarkdownVisible(string expected) => markdown.IsEffectivelyVisible && markdown.Bounds.Height > 0 &&
                markdown.SourceText == expected && Plain() is null && Count() is null;
            void Switch(string source)
            {
                var selected = offer with { ReleaseNotes = source };
                SetRelease(workspace, selected);
                notify.Invoke(workspace, null);
                Pump(150);
                Require(InertOwner(selected, source), "same-card regression preserves exact selected offer and disabled update controls");
            }

            WaitFor(() => card.IsEffectivelyVisible && RawVisible(), "actual initial raw counted release notes mount");
            Require(InertOwner(offer, raw), "offline update controls remain disabled and original raw offer is exact");
            Switch(html);
            WaitFor(() => Plain()?.Text == "• Newer fix\n• Older fix" && Count() is null &&
                !markdown.IsEffectivelyVisible && string.IsNullOrEmpty(markdown.SourceText),
                "actual same-card HTML keeps two newest-first inert items, omits contributor/footer and retires prior raw count");
            Switch(generated);
            WaitFor(() => MarkdownVisible(generatedVisible), "actual same-card generated summary retains existing order and hides duplicate folded list");
            Switch(manual);
            WaitFor(() => MarkdownVisible(manual), "actual same-card ordinary Markdown remains exact and no count is retained");
            Switch(raw);
            WaitFor(RawVisible, "actual same-card raw count and newest order return after ordinary notes");
            Console.WriteLine("native passive release notes regression accepted: existing HTML and generated summary fixtures, same-card raw/HTML/generated/manual switch, exact offer and disabled update controls");
        }
        finally { window.Close(); }
    }
}
