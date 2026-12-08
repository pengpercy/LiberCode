using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3InlineSkillsTests
{
    private sealed record Skill(string Name, string? DisplayName);

    [Fact] // Frozen packages/shared/src/inlineSkills.test.ts:5.
    public void PreservesOffsetsFirstIdentityUnknownSyntaxAndNamespacedTokens()
    {
        var first = new Skill("design", "Design");
        var duplicate = new Skill("design", "Other design");
        var namespaced = new Skill("pdf:pdf", null);
        const string text = "Use $design then $missing and $pdf:pdf, $pdf:pdf $design";
        var matches = ComposerInlineSkills.Find(text, [first, duplicate, namespaced], skill => skill.Name).ToArray();
        Assert.Equal([(4, 11, "$design"), (40, 48, "$pdf:pdf"), (49, 56, "$design")],
            matches.Select(match => (match.Start, match.End, match.RawText)));
        Assert.Same(first, matches[0].Skill);
        Assert.Same(namespaced, matches[1].Skill);
        Assert.Same(first, matches[2].Skill);
        Assert.Equal("Use Design then $missing and $pdf:pdf, pdf:pdf Design", Preview(text, first, duplicate, namespaced));
    }

    [Fact]
    public void KeepsCurrencyLiteralCodeAndExternalLinkLabelsUntouchedInNativePreview()
    {
        var known = new Skill("design", "  Design  ");
        var money = new Skill("20k", "Not a real skill here");
        var matches = ComposerInlineSkills.Find("€design $Design $20k and $design", [known, money], skill => skill.Name).ToArray();
        Assert.Equal(["$design", "$design"], matches.Select(match => match.RawText));
        Assert.Equal("Design `before $design after` [before $design after](https://example.invalid)\n" +
            "```text\nexample $design\n```\nDesign",
            Preview("$design `before $design after` [before $design after](https://example.invalid)\n" +
                "```text\nexample $design\n```\n$design", known));
    }

    private static string Preview(string text, params Skill[] skills) =>
        ComposerInlineSkills.ProjectPreview(text, skills, skill => skill.Name, skill => skill.DisplayName);
}
