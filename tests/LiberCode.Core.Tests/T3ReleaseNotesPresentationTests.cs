using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ReleaseNotesPresentationTests
{
    private const string GeneratedPrefix = "**v1.2.4** · 12 changes from 3 contributors\n" +
        "## Highlights\nLink machines (beta).\n## Fixes\n";

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void KeepsGeneratedSummaryAndFixOrderButDropsTheFinalFoldedFullList(string newline)
    {
        var shown = GeneratedPrefix + string.Join('\n', Enumerable.Range(1, 9).Select(i => $"- Fix {i} (#{i})"));
        var body = shown + "\n\n<details>\n<summary>Full changelog</summary>\n" +
            "* fix: duplicate raw entry by @human in https://example.invalid/pull/1\n</details>\n";
        Assert.Equal(shown.Replace("\n", newline, StringComparison.Ordinal),
            ReleaseNotesPresentation.VisibleMarkdown(body.Replace("\n", newline, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void ExistingLegacyPluralContributorNotesStillHideTheDuplicateFullList(string newline)
    {
        var shown = "**v9.2.0** · 2 changes from 1 contributors\n" +
            "## Highlights\n- Existing highlights\n## Fixes\n- Existing fix";
        var body = shown + "\n\n<details>\n<summary>Full changelog</summary>\n- Raw duplicate\n</details>";
        Assert.True(ReleaseNotesPresentation.VisibleMarkdown(body.Replace("\n", newline, StringComparison.Ordinal)) ==
                    shown.Replace("\n", newline, StringComparison.Ordinal),
            "A legacy highlights/fixes envelope with a single pluralized contributor still hides its folded duplicate.");
    }

    [Fact]
    public void ModernLookingNotesWithALegacyPluralCountStayUnchanged()
    {
        const string notes = "**v9.2.0** · 2 changes from 1 contributors\n\n" +
            "- **Modern note.** Looks like current generated prose.\n\n" +
            "<details>\n<summary>Full changelog</summary>\n- Authored text\n</details>";
        Assert.Same(notes, ReleaseNotesPresentation.VisibleMarkdown(notes));
    }

    [Theory]
    [InlineData("1 change from 1 contributor")]
    [InlineData("2 changes from 1 contributor")]
    [InlineData("1 change from 2 contributors")]
    public void GeneratedSingularCountsStillHideTheDuplicateFullChangelog(string counts)
    {
        var visible = $"**v1.2.4** · {counts}\n" +
            "## Highlights\nOne shorter release.\n## Fixes\n- Fix retained";
        var body = visible + "\n\n<details>\n<summary>Full changelog</summary>\n- Raw duplicate\n</details>\n";
        Assert.True(visible == ReleaseNotesPresentation.VisibleMarkdown(body),
            "A generated release with singular counts must not show the duplicate folded changelog.");
    }

    [Theory]
    [InlineData("several changes from 2 contributors")]
    [InlineData("1 changes from 1 contributors")]
    [InlineData("01 change from 2 contributors")]
    public void AnAuthoredGeneratedLookingHeaderDoesNotCauseChangelogLoss(string counts)
    {
        var body = $"**v1.2.4** · {counts}\n" +
            "## Highlights\nAuthored notes.\n## Fixes\n- Fix retained\n" +
            "<details>\n<summary>Full changelog</summary>\n- Visible authored text\n</details>\n";
        Assert.Same(body, ReleaseNotesPresentation.VisibleMarkdown(body));
    }

    [Theory]
    [InlineData("- **Window restore.** Keeps the conversation visible.\n- **Copying.** Keeps a selected fragment.")]
    [InlineData("- **Window restore.** Keeps the conversation visible.\n\n### Plus 2 more bug fixes and performance improvements.")]
    [InlineData("- **Window restore.** Keeps the conversation visible.\n\n### Plus 1 more performance improvement.")]
    [InlineData("**2 bug fixes.**")]
    public void ModernGeneratedSummariesStillHideTheDuplicateFullChangelog(string summary)
    {
        var shown = "**v1.2.4** · 3 changes from 2 contributors\n\n" + summary;
        var notes = shown + "\n\n<details>\n<summary>Full changelog</summary>\n- Raw duplicate\n</details>\n";
        Assert.True(shown == ReleaseNotesPresentation.VisibleMarkdown(notes),
            "The modern generated release summary must not show the duplicate folded changelog.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("- **Window restore.** Keeps the conversation visible.\n\nA hand-written follow-up.")]
    [InlineData("- **Window restore.** Keeps the conversation visible.\n\n### Plus 9 more improvements.")]
    [InlineData("- **Window restore.** Keeps the conversation visible.\n\n### Plus 2 more bug fixes.\n- **Another.** After the generated footer.")]
    public void AHandAuthoredOrMissingModernSummaryDoesNotHideFoldedNotes(string summary)
    {
        var notes = "**v1.2.4** · 3 changes from 2 contributors\n\n" + summary +
            "\n\n<details>\n<summary>Full changelog</summary>\n- Authored contents\n</details>\n";
        Assert.Same(notes, ReleaseNotesPresentation.VisibleMarkdown(notes));
    }

    [Theory]
    [InlineData("# Hand-written notes\n<details>\n<summary>Full changelog</summary>\n- authored\n</details>")]
    [InlineData("<h2>What's Changed</h2><ul><li>Older fix</li><li>Newer fix</li></ul>")]
    [InlineData("- feat: first change\n- fix: second change\n## New Contributors\n- Someone")]
    public void AuthoredMarkdownAndOtherSourceShapesStayUnchanged(string body) =>
        Assert.Same(body, ReleaseNotesPresentation.VisibleMarkdown(body));

    [Fact]
    public void NeverHidesExamplesLaterContentOrNestedDetails()
    {
        foreach (var tail in new[]
        {
            "```html\n<details>\n<summary>Full changelog</summary>\n</details>",
            "<details>\n<summary>Full changelog</summary>\n</details>\nLater visible notes.",
            "<details>\n<summary>Full changelog</summary>\n<details>\n</details>\n</details>",
            "<details>\n<summary>Other details</summary>\n- keep\n</details>"
        })
        {
            var body = GeneratedPrefix + "- Fix retained\n" + tail;
            Assert.Same(body, ReleaseNotesPresentation.VisibleMarkdown(body));
        }
    }
}
