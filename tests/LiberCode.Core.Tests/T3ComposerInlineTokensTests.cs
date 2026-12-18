using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.ComposerInlineTokenKind;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerInlineTokensTests
{
    [Fact] // T3 composerInlineTokens.test.ts:18
    public void CollectsMixedTokensByExactSourceRange()
    {
        const string source = "Use $ui and inspect [Chat.tsx](src/Chat.tsx) with @AGENTS.md please";
        Assert.Equal(new ComposerInlineToken[] {
            new(Skill, "ui", "$ui", 4, 7),
            new(Mention, "src/Chat.tsx", "[Chat.tsx](src/Chat.tsx)", 20, 44),
            new(Mention, "AGENTS.md", "@AGENTS.md", 50, 60)
        }, ComposerInlineTokens.Collect(source));
    }

    [Theory] // T3 :46, :54, :76, :80, :170, :200
    [InlineData("I'll pay $20 tomorrow")]
    [InlineData("Budget is $1_000 total")]
    [InlineData("Budget is $20k tomorrow")]
    [InlineData("Cost is $100M total")]
    [InlineData("Limit is $1e6 here")]
    [InlineData("Use $ui")]
    [InlineData("Inspect @AGENTS.md")]
    [InlineData("Install @expo/ui next")]
    [InlineData("@namespace.foo(bar)\nclass Example {}")]
    [InlineData("Ignore @... and @expo/ui, next")]
    [InlineData("Check [a.md](a.md).x next")]
    [InlineData("see [checkout.png](t3-context://v1/image/ctx_abc) ok")]
    [InlineData("see ![ctx_abc](t3-context://v1/image/ctx_abc) ok")]
    [InlineData("[docs](https://example.com/docs) ")]
    [InlineData("[reports:final.md](reports:final.md) ")]
    [InlineData("[guide.md](//example.com/docs/guide.md) ")]
    [InlineData("[guide.md](%2F%2Fexample.com/docs/guide.md) ")]
    [InlineData("before `[a.md](a.md) test` later")]
    [InlineData(@"formula \(\text{@AGENTS.md & $ui }\) ends")]
    public void LeavesOrdinaryIncompleteOrUntrustedSyntaxLiteral(string text)
    {
        Assert.Empty(ComposerInlineTokens.Collect(text));
        Assert.Equal(text, ComposerInlineTokens.FileLinksToPlainText(text));
    }

    [Theory] // Exact source positions from T3 :84, :99, :148 and :158.
    [InlineData("""@"C:\My Files\notes.md" """, @"C:\My Files\notes.md", """@"C:\My Files\notes.md" """, 0)]
    [InlineData("Read @AGENTS.md. Thanks", "AGENTS.md", "@AGENTS.md", 5)]
    [InlineData("see @AGENTS.md, please", "AGENTS.md", "@AGENTS.md", 4)]
    [InlineData("(see @AGENTS.md). Next", "AGENTS.md", "@AGENTS.md", 5)]
    [InlineData("Check @dir/file(1). Next", "dir/file(1)", "@dir/file(1)", 6)]
    [InlineData("""Read @"AGENTS.md." Thanks""", "AGENTS.md.", """@"AGENTS.md." """, 5)]
    [InlineData("Check [a.md](a.md). Thanks", "a.md", "[a.md](a.md)", 6)]
    [InlineData("(see [a.md](a.md)), next", "a.md", "[a.md](a.md)", 5)]
    [InlineData("Look **at [a.md](a.md)** now", "a.md", "[a.md](a.md)", 10)]
    [InlineData("*[a.md](a.md) is new* now", "a.md", "[a.md](a.md)", 1)]
    [InlineData("~~[a.md](a.md)~~ now", "a.md", "[a.md](a.md)", 2)]
    public void PreservesAuthoredTokenBoundaries(string text, string value, string source, int start) =>
        Assert.Equal(new(Mention, value, source.TrimEnd(), start, start + source.TrimEnd().Length),
            Assert.Single(ComposerInlineTokens.Collect(text)));

    [Fact]
    public void ReadsManyPunctuatedMentionsWithoutTimingDependentTruncation()
    {
        var text = string.Concat(Enumerable.Repeat("Check @dir/file(1). Next ", 1_000));
        var tokens = ComposerInlineTokens.Collect(text);
        Assert.Equal(1_000, tokens.Count);
        Assert.All(tokens, token => Assert.Equal("dir/file(1)", token.Value));
    }

    [Fact]
    public void MalformedQuotedMentionDoesNotSwallowLaterIndependentMentions()
    {
        Assert.Equal(["AGENTS.md"], ComposerInlineTokens.Collect("""before @"unterminated text @AGENTS.md please""")
            .Select(token => token.Value));
        Assert.Equal(["AGENTS.md", "NEXT.md"], ComposerInlineTokens.Collect("""before @"bad @AGENTS.md here"continued @NEXT.md please""")
            .Select(token => token.Value));
        Assert.Equal(["closed @inner.md here", "NEXT.md"], ComposerInlineTokens.Collect("""before @"closed @inner.md here" @NEXT.md please""")
            .Select(token => token.Value));
    }

    [Fact]
    public void RecognizesManyShortWrappedLinksWithoutWallClockTimeout()
    {
        var text = string.Concat(Enumerable.Repeat("*[a.md](a.md) is new* now ", 1_000));
        Assert.Equal(1_000, ComposerInlineTokens.Collect(text).Count);
    }

    [Fact]
    public void RejectsDeepOrIncompleteDraftLinkCandidatesWithoutRewritingTheirText()
    {
        var longLabel = new string('x', 513);
        var candidates = new[] {
            new string('[', 20_000) + "a.md](a.md) ",
            $"[{longLabel}](x/{longLabel}) ",
            "[a.md](a.md" + new string('a', 12_000) + " ",
            "[a.md](a.md ",
            @"[x](//untrusted.invalid/x) ",
            @"[x](%5C%5Cuntrusted.invalid%5Cx) ",
            "[a.md](a.md)not-a-delimiter "
        };
        foreach (var candidate in candidates)
        {
            Assert.Empty(ComposerInlineTokens.Collect(candidate));
            Assert.Equal(candidate, ComposerInlineTokens.FileLinksToPlainText(candidate));
        }
    }

    [Fact] // T3 :59, projection only (native editor retains source text).
    public void KeepsExactPreviouslyConfirmedTrailingToken()
    {
        const string source = "[package.json](package.json)";
        var confirmed = ComposerInlineTokens.Collect(source + " ");
        Assert.Empty(ComposerInlineTokens.Collect(source));
        Assert.Equal(new(Mention, "package.json", source, 0, 28),
            Assert.Single(ComposerInlineTokens.Collect(source, confirmed)));
        Assert.Empty(ComposerInlineTokens.Collect(source.Replace("package", "changed"), confirmed));
    }

    [Theory] // T3 :179 and :190
    [InlineData("app/routes/posts.$postId.tsx")]
    [InlineData("pages/posts/[id].tsx")]
    [InlineData("C#/Program.cs")]
    [InlineData("icon@2x.png")]
    public void ReadsNativeSerializedNameWithoutLosingPunctuation(string path)
    {
        var source = ComposerFileLink.Serialize(path);
        Assert.Equal(new(Mention, path, source, 4, 4 + source.Length),
            Assert.Single(ComposerInlineTokens.Collect($"fix {source} please")));
    }

    [Fact] // T3 :213 (used in native QueuePreviewText).
    public void ProjectsOnlyFileLinksToTheirLabelAndKeepsAllAuthoredDraftTextOutsideThem()
    {
        var mentions = new[] { "src/foo.ts", ".gitignore", "pkg/__init__.py", "docs/My File (draft).md",
            "notes/[TODO].md", "notes/~~draft~~.md", "notes/&#91;TODO&#93;.md" }.Select(ComposerFileLink.Serialize);
        Assert.Equal("Review foo.ts .gitignore __init__.py My File (draft).md [TODO].md ~~draft~~.md &#91;TODO&#93;.md",
            ComposerInlineTokens.FileLinksToPlainText("Review " + string.Join(' ', mentions)));
        const string web = "See [docs](https://example.com) and [the config](src/config.ts)";
        Assert.Equal(web, ComposerInlineTokens.FileLinksToPlainText(web));
        Assert.Equal("See [WIP and app.ts please",
            ComposerInlineTokens.FileLinksToPlainText("See [WIP and [app.ts](src/app.ts) please"));
    }

    [Theory] // Frozen composerInlineTokens.test.ts:239
    [InlineData("use $ui-taste $ui-ux-pro-max")]
    [InlineData("look at @AGENTS.md")]
    [InlineData("Review [package.json](package.json).")]
    [InlineData("Check **[a.md](a.md)**")]
    [InlineData("Check *[a.md](a.md)*")]
    [InlineData("Check ~~[a.md](a.md)~~")]
    public void RestoresTrailingSpaceForRecalledChip(string sent)
    {
        var restored = ComposerInlineTokens.RestoreTrailingTokenSpace(sent);
        Assert.Equal(sent + " ", restored);
        Assert.Equal(restored, ComposerInlineTokens.RestoreTrailingTokenSpace(restored));
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain prompt.")]
    [InlineData("keep @AGENTS.md ")]
    [InlineData("keep @AGENTS.md\t")]
    [InlineData("money $20")]
    [InlineData("install @expo/ui")]
    [InlineData("visit [guide.md](https://example.test/guide.md)")]
    [InlineData("literal `@AGENTS.md`")]
    [InlineData("fence:\n```\nlook at @AGENTS.md")]
    [InlineData("mention @AGENTS.md then plain text")]
    public void LeavesNonTrailingLiteralAndAlreadyDelimitedTextUnchanged(string sent) =>
        Assert.Same(sent, ComposerInlineTokens.RestoreTrailingTokenSpace(sent));

    [Fact]
    public void DoesNotExceedEditorProjectionBudget()
    {
        const string token = " @AGENTS.md";
        var bounded = new string('a', 32_767 - token.Length) + token;
        var oversized = bounded.Insert(0, "a");
        Assert.Equal(bounded + " ", ComposerInlineTokens.RestoreTrailingTokenSpace(bounded));
        Assert.Same(oversized, ComposerInlineTokens.RestoreTrailingTokenSpace(oversized));
    }
}
