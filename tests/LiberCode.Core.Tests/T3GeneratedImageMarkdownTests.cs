using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3GeneratedImageMarkdownTests
{
    // Frozen T3 packages/shared/src/generatedImageMarkdown.test.ts:6, :12, :37; assertions :48–52.
    public static TheoryData<string, string[], string> FrozenRows => new()
    {
        { "Done.", ["/tmp/a.png", "/tmp/b.png", "/tmp/a.png"],
            "Done.\n\n![](</tmp/a.png>)\n\n![](</tmp/b.png>)" },
        {
            """
            ![A](</tmp/a b.png>) ![B](c:\Users\me\.codex\b.png) ![C][a\*b] ![D][unc]

            [a\*b]: c:\Users\me\.codex\c.png
            [unc]: <\\HOST\Share\d.png>

            ![E](file://host/share/e.png)
            """,
            ["/tmp/a b.png", @"C:\Users\Me\.codex\b.png", @"C:\Users\Me\.codex\c.png",
             @"\\host\share\d.png", @"\\HOST\SHARE\e.png", "/tmp/C.png"],
            """
            ![A](</tmp/a b.png>) ![B](c:\Users\me\.codex\b.png) ![C][a\*b] ![D][unc]

            [a\*b]: c:\Users\me\.codex\c.png
            [unc]: <\\HOST\Share\d.png>

            ![E](file://host/share/e.png)

            ![](</tmp/C.png>)
            """
        },
        {
            "",
            [@"C:\Users\me\a b#1.png", @"\\host\share\a.png", "/tmp/a#b?100%25&copy;\\!\n<x>.png"],
            "![](<C:/Users/me/a b%231.png>)\n\n![](<file://host/share/a.png>)\n\n![](</tmp/a%23b%3F100%2525%26copy;%5C!%0A\\<x\\>.png>)"
        }
    };

    [Theory]
    [MemberData(nameof(FrozenRows))]
    public void T3ExactAppendedEmbedsAndSecondPassAreIdempotent(string markdown, string[] saved, string expected)
    {
        var result = GeneratedImageMarkdown.AppendEmbeds(markdown, saved);
        Assert.Equal(expected, result);
        Assert.Equal(result, GeneratedImageMarkdown.AppendEmbeds(result, saved));
    }

    [Fact]
    public void DirectManagedPathsCanBeIdentifiedWithoutOpeningOrProbing()
    {
        var root = Path.Combine(Path.GetTempPath(), "libercode-imaginary-root");
        var snapshot = Path.Combine(root, "managed image.png");
        Assert.True(LocalMarkdownImage.TargetsManagedRoot($"<{snapshot}>", null, root));
        Assert.True(LocalMarkdownImage.TargetsManagedRoot(new Uri(snapshot).AbsoluteUri, null, root));
        Assert.True(LocalMarkdownImage.TargetsManagedRoot("managed%20image.png", root, root));
        Assert.False(LocalMarkdownImage.TargetsManagedRoot("../unrelated.png", root, root));
        Assert.False(LocalMarkdownImage.TargetsManagedRoot("file://host.invalid/share/not-an-image.png", root, root));
    }

    [Fact]
    public void ProductionIdentityPlannerMatchesOnlyImagesOutsideCodeAndOnlyExactPosixCase()
    {
        const string absolute = "/tmp/native #.png";
        const string body = """
            `![code](</tmp/native %23.png>)`
            [ordinary link](</tmp/native %23.png>)
            ![wrong case](</tmp/Native %23.png>)

            ```sh
            ![fenced](</tmp/native %23.png>)
            ```
            ![actual][A\*b]
            [a\*b]: </tmp/native %23.png>
            """;
        var key = GeneratedImageMarkdown.PathIdentity(absolute);
        Assert.NotNull(key);
        Assert.Equal(64, key.Length);
        var plan = GeneratedImageMarkdown.PlanEmbedIdentities(body, [key, GeneratedImageMarkdown.PathIdentity("/tmp/other.png")]);
        var match = Assert.Single(plan.Matches);
        Assert.Equal("![actual][A\\*b]", body[match.Start..match.End]);
        Assert.Equal(0, match.SavedIndex);
        Assert.Equal(new[] { 1 }, plan.Missing);
        Assert.Empty(GeneratedImageMarkdown.PlanEmbedIdentities(body, [null]).Matches);
    }
}
