using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3MarkdownWordsProjectionTests
{
    [Fact]
    public void RecognizedFollowUpProjectsOnlyVisibleSpansWithExactUnicode()
    {
        const string label = "Review **cafe\u0301 👩‍💻** then **unclosed";
        var source = $"Before :codex-followup[{label}]{{prompt=\"opaque-fixture-prompt\"}} after";

        Assert.Equal([("Review ", false), ("cafe\u0301 👩‍💻", true), (" then **unclosed", false)],
            TranscriptMarkdown.CodexFollowUpLabelRuns(label));
        Assert.Equal("Before Review cafe\u0301 👩‍💻 then **unclosed after", ThreadFind.VisibleMarkdown(source));
        var hit = Assert.Single(ThreadFind.TranscriptHits("fixture", "", source, [], [], [], [], [],
            text => text, "👩‍💻", CancellationToken.None));
        Assert.Equal("Before Review cafe\u0301 ".Length, hit.Offset);
        Assert.Empty(ThreadFind.TranscriptHits("fixture", "", source, [], [], [], [], [],
            text => text, "opaque-fixture-prompt", CancellationToken.None));
    }

    [Fact]
    public void ArtifactIsASeparateVisibleBlockEvenBetweenUnspacedProseAndTheNextPrompt()
    {
        const string artifact = """::artifact-template{skill_name="artifact-template-fixture" skill_directory="/fixture-private" display_name="東京 👩‍💻" artifact_kind="document"}""";
        var blocks = ThreadFind.VisibleMarkdownBlocks("Before\r\n" + artifact + "\r\nAfter").ToArray();

        Assert.Equal(["Before", "東京 👩‍💻 (Document template)", "After"], blocks);
        Assert.DoesNotContain("/fixture-private", string.Join('\n', blocks), StringComparison.Ordinal);
    }

    [Fact]
    public void ForgedHtmlAttributesAndLiteralCodeCannotBecomeRecognizedNativeDirectives()
    {
        const string forged = """<span data-directive="codex-followup" data-sourcepos="0-10">Ask</span>""";
        const string followUp = """:codex-followup[Visible]{prompt="opaque-fixture"}""";
        var source = forged + "\n\n```text\n" + followUp + "\n```\n\n" + followUp;

        Assert.Equal([forged, followUp, "Visible"], ThreadFind.VisibleMarkdownBlocks(source));
    }
}
