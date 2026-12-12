using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativeHtmlReleaseNotesTests
{
    [Fact]
    public void CanonicalFrozenHtmlShowsNewestItemsAndOmitsTheContributorAndChangelogSections()
    {
        const string html = "<h2>What's Changed</h2><ul><li>Older fix</li><li>Newer fix</li></ul>" +
            "<h2>New Contributors</h2><ul><li>@human made their first contribution</li></ul>" +
            "<h2>Full Changelog</h2>";
        Assert.Equal("• Newer fix\n• Older fix", ReleaseNotesPresentation.VisibleGitHubHtml(html));
    }

    [Fact]
    public void GitHubLinksAndInlineMarkupBecomeTextWithoutDestinationsOrEvaluation()
    {
        const string html = "<h2>What's Changed</h2><ul><li>Fix <code>a&amp;b</code> by " +
            "<a href='https://example.invalid/user'>@human</a> &lt;build&gt;</li></ul>" +
            "<p><strong>Full Changelog</strong>: <a href='https://example.invalid/compare'>1...2</a></p>";
        Assert.Equal("• Fix a&b by @human <build>", ReleaseNotesPresentation.VisibleGitHubHtml(html));
    }

    [Theory]
    [InlineData("## Ordinary Markdown\n- note\n<h2>What's Changed</h2><ul><li>example</li></ul>")]
    [InlineData("<h2>Legal notes</h2><ul><li>ordinary HTML</li></ul>")]
    [InlineData("<h2>What's Changed</h2><ul><li><script>example</script></li></ul>")]
    [InlineData("<h2>What's Changed</h2><ul><li>change</li></ul><h2>Unrecognized section</h2>")]
    [InlineData("<h2>What's Changed</h2><ul><li>change</ul>")]
    public void OrdinaryOrAmbiguousNotesRetainTheExistingMarkdownRoute(string notes)
    {
        Assert.Null(ReleaseNotesPresentation.VisibleGitHubHtml(notes));
        Assert.Same(notes, ReleaseNotesPresentation.VisibleMarkdown(notes));
    }
}
