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
    // Frozen releaseNotes.test.ts:6, raw list presentation only. This is
    // an inert selected stable offer, not an update or network request.
    internal static void NativeRawGitHubReleaseNotes()
    {
        const string body = """
            - feat: first change
            - fix: second change
            - fix: third change
            - fix: fourth change
            - fix: fifth change
            - fix: sixth change
            - fix: seventh change
            - fix: eighth change
            - fix(web): keep long task drawers usable on small screens by @human in #8313
            - fix(opencode): handle child approvals, stops, and model catalogs by @human in #8480
            ## New Contributors
            - @human made their first contribution in #8435
            **Full Changelog**: https://github.com/pingdotgg/t3code/compare/old...new
            """;
        const string expected = """
            • fix(opencode): handle child approvals, stops, and model catalogs by @human in #8480
            • fix(web): keep long task drawers usable on small screens by @human in #8313
            • fix: eighth change
            • fix: seventh change
            • fix: sixth change
            • fix: fifth change
            • fix: fourth change
            • fix: third change
            """;
        var workspace = UpdateFixture(motion: false);
        var offer = new AvailableUpdate(new Version(1, 2, 3), "v1.2.3", body, "https://example.invalid/release", null);
        SetRelease(workspace, offer);
        var card = new AppUpdateCard { DataContext = workspace };
        var window = new Window { Content = card, Width = 400, Height = 600 };
        window.Show(); window.Activate();
        try
        {
            Pump(180);
            var markdown = card.GetVisualDescendants().OfType<MarkdownBody>().Single();
            SelectableTextBlock? Plain() => card.GetVisualDescendants().OfType<SelectableTextBlock>().SingleOrDefault(block =>
                block.GetType() == typeof(SelectableTextBlock) && block.IsEffectivelyVisible && block.Bounds.Height > 0);
            TextBlock? Count() => card.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(block =>
                block.Name == "RawReleaseNotesCount" && block.IsEffectivelyVisible && block.Bounds.Height > 0);
            bool OriginalRoute(string source) => markdown.IsEffectivelyVisible && markdown.Bounds.Height > 0 &&
                markdown.SourceText == source && Plain() is null && Count() is null;
            bool ExactRaw(string source, int count) => Plain()?.Text == source &&
                Count()?.Text is { } label && (label == $"Changes: {count}" || label == $"更改：{count}") &&
                !markdown.IsEffectivelyVisible && string.IsNullOrEmpty(markdown.SourceText);
            var pending = typeof(MainWindowViewModel).GetField("_pendingUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            bool SameOffer(AvailableUpdate selected) => ReferenceEquals(pending.GetValue(workspace), selected) &&
                workspace.AvailableUpdateVersion == selected.TagName && selected.MatchedAsset is null &&
                !workspace.UpdateCanDownload && !workspace.IsInstallingAppUpdate;
            WaitFor(() => card.IsEffectivelyVisible && workspace.UpdateHasNotes &&
                (OriginalRoute(body) || ExactRaw(expected, 10)), "exact selected stable raw notes mount in the real update card");
            Require(SameOffer(offer) && offer.ReleaseNotes == body, "selected stable offer and exact raw notes remain unchanged");
            Console.WriteLine("native raw GitHub release notes preflight: exact stable selected offer and mounted raw release card, no download or installer action");
            if (OriginalRoute(body)) Console.WriteLine("native raw GitHub release notes old outcome: full chronological raw Markdown instead of counted newest eight");
            Require(ExactRaw(expected, 10),
                "native raw GitHub release notes red: selected raw changes must display newest eight and the total ten");
            Require(SameOffer(offer) && offer.ReleaseNotes == body &&
                !Plain()!.Text!.Contains("first change", StringComparison.Ordinal) &&
                !Plain()!.Text!.Contains("second change", StringComparison.Ordinal) &&
                !Plain()!.Text!.Contains("Full Changelog", StringComparison.Ordinal) &&
                !Plain()!.Text!.Contains("New Contributors", StringComparison.Ordinal),
                "only exact newest eight inert selectable lines are mounted; footer and earlier changes stay in source only");

            var notify = typeof(MainWindowViewModel).GetMethod("NotifyUpdate", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void Show(AvailableUpdate selected)
            {
                SetRelease(workspace, selected);
                notify.Invoke(workspace, null);
                Pump(140);
                Require(SameOffer(selected), "changing selected offer remains passive and exact");
            }
            // Switch the real same card to an ordinary manually authored note,
            // malformed envelope and a different synthetic nonstable tag.
            foreach (var manual in new[]
            {
                "## Handwritten\n- Keep these ordinary changes in order",
                body.Replace("## New Contributors", "## Other notes", StringComparison.Ordinal),
                body.Replace("https://github.com/", "https://example.invalid/", StringComparison.Ordinal),
                body + "\nAdditional editor note",
                body.Replace("- fix: second change", "  - fix: second change", StringComparison.Ordinal),
            })
            {
                var other = offer with { ReleaseNotes = manual };
                Show(other);
                WaitFor(() => OriginalRoute(manual), "manual or ambiguous notes retain exact native Markdown and no count");
                Require(other.ReleaseNotes == manual, "unrecognized release text remains exact");
            }
            var nightly = offer with { TagName = "v1.2.3-nightly.20260828.1213" };
            Show(nightly);
            WaitFor(() => OriginalRoute(body), "raw note projection excludes a noncanonical selected version label");

            const string second = "- fix: another literal change\r\n- feat: code <content> by @human in #10\r\n\r\n" +
                "**Full Changelog**: https://github.com/pingdotgg/t3code/compare/old...new\r\n";
            var replacement = offer with { ReleaseNotes = second };
            Show(replacement);
            WaitFor(() => ExactRaw("• feat: code <content> by @human in #10\n• fix: another literal change", 2),
                "new exact same-tag offer recomputes count and passive literal text");
            Require(replacement.ReleaseNotes == second, "CRLF source and literal angle bracket data remain exact");

            // Further bounded lexical refusals exercise the same production
            // projection without mounting deliberately oversized or invalid text.
            var parser = typeof(ReleaseNotesPresentation).GetMethod("VisibleGitHubMarkdown", BindingFlags.Static | BindingFlags.Public)!;
            const string footer = "\n**Full Changelog**: https://github.com/pingdotgg/t3code/compare/old...new";
            foreach (var refused in new[]
            {
                "- fix: " + new string('x', 221) + footer,
                string.Join('\n', Enumerable.Range(1, 513).Select(i => $"- fix: row {i}")) + footer,
                "- fix: x\u202e" + footer,
                "- fix: x\ud800" + footer,
                "- fix: x\r- fix: y" + footer,
                "- fix: x\n## New Contributors\n- @human made their first contribution in #0" + footer,
                "- fix: x" + footer.Replace("old...new", "old...new...other", StringComparison.Ordinal),
            })
                Require(parser.Invoke(null, [refused]) is null, "unbounded, noncanonical or invalid Unicode raw list remains unprojected");
            Show(offer);
            WaitFor(() => ExactRaw(expected, 10), "returning to the original offer recomputes its exact ten count");
            Console.WriteLine("native raw GitHub release notes accepted: exact newest eight and ten count, source unchanged, passive same-card offer replacement and strict fallback");
        }
        finally { window.Close(); }
    }
}
