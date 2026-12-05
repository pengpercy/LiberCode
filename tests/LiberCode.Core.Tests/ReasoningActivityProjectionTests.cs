using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReasoningActivityProjectionTests
{
    [Theory]
    [InlineData("**Inspect repository**\n\nOther details.", "Inspect repository")]
    [InlineData("Use **bold**, ***both***, 这是**重点**内容 and **Read**/**Write**.", "Use bold, both, 这是重点内容 and Read/Write.")]
    [InlineData("Compare **/*.ts, packages/**/src/**/*.ts, and dist/**.", "Compare **/*.ts, packages/**/src/**/*.ts, and dist/**.")]
    [InlineData("Compute 2**3 = 8, (a+b)**(n-1), arr[i]**2, and 2 ** 3.", "Compute 2**3 = 8, (a+b)**(n-1), arr[i]**2, and 2 ** 3.")]
    [InlineData("Search `**/foo/**` and `2**3` next.", "Search **/foo/** and 2**3 next.")]
    [InlineData("Redacted ****1234 here.", "Redacted ****1234 here.")]
    [InlineData("**Inspecting the repo\n\nCheck packages/**", "Inspecting the repo Check packages/**")]
    [InlineData("## Heading with [a label](https://example.com)\r\n当前阶段完成。后续内容。", "Heading with a label 当前阶段完成。")]
    [InlineData(" \r\n ", "Thinking")]
    public void PreviewKeepsLiteralAsterisksAndNormalizesVisibleMarkdown(string source, string expected) =>
        Assert.Equal(expected, ReasoningActivityProjection.Preview(source, "Thinking"));

    [Fact]
    public void PreviewNeverSplitsAnExtendedGraphemeAtItsBoundary()
    {
        var prefix = new string('a', ReasoningActivityProjection.MaximumPreviewCharacters - 1);
        const string combining = "e\u0301";
        Assert.Equal(prefix, ReasoningActivityProjection.Preview(prefix + combining + "tail", ""));
        Assert.Equal(prefix, ReasoningActivityProjection.Preview(prefix + "👩‍💻tail", ""));
    }

    [Fact]
    public void SnapshotAndDeltasKeepTheirSlotAcrossToolsAndDoNotConflateWithAnonymousText()
    {
        List<TurnActivityItem> rows = [];
        Assert.True(Apply("same-id", "**First", when: "first"));
        rows.Add(new("same-id", ActivityKind.Tool, "run", "", "tool"));
        Assert.True(Apply("second", " unrelated"));
        Assert.True(Apply("same-id", " pass**"));
        Assert.Equal("**First pass**", rows[0].Detail);
        Assert.True(Apply("same-id", "corrected", replace: true));
        Assert.False(Apply("same-id", "corrected", replace: true));
        Assert.True(Apply(null, "anonymous"));
        Assert.True(Apply(null, " has spaces"));
        Assert.True(Apply(null, "after output", allowAnonymousContinuation: false));
        Assert.True(Apply("same-id", "", replace: true));
        Assert.False(Apply("unknown", "", replace: true));

        Assert.Equal(5, rows.Count);
        Assert.Equal("", rows[0].Detail);
        Assert.Equal("first", rows[0].Timestamp);
        Assert.Equal(ActivityKind.Tool, rows[1].Kind);
        Assert.Equal(" unrelated", rows[2].Detail);
        Assert.Equal("anonymous has spaces", rows[3].Detail);
        Assert.Equal("after output", rows[4].Detail);
        Assert.True(Apply("same-id", "again"));
        Assert.Equal("again", rows[0].Detail);
        Assert.Equal("first", rows[0].Timestamp);

        bool Apply(string? id, string text, bool replace = false, bool allowAnonymousContinuation = true,
            string when = "later") => ReasoningActivityProjection.Apply(rows, id, text, replace, allowAnonymousContinuation, when);
    }

    [Fact]
    public void ReasoningRowsAndDetailAreBoundedAndWhitespaceDeltasCanCloseAWord()
    {
        List<TurnActivityItem> rows = [];
        Assert.True(Apply("1", "start"));
        Assert.True(Apply("1", " "));
        Assert.True(Apply("1", "end"));
        Assert.Equal("start end", Assert.Single(rows).Detail);
        var max = ReasoningActivityProjection.MaximumDetailCharacters;
        Assert.True(Apply("1", new string('a', max - 1) + "😄!", replace: true));
        Assert.Equal(max - 1, rows[0].Detail.Length);
        Assert.False(Apply("1", "😄"));
        Assert.True(Apply("1", "!"));
        Assert.Equal(max, rows[0].Detail.Length);
        Assert.False(Apply("1", "discard excess"));
        Assert.False(Apply(new string('b', 513), "bad provider key"));
        Assert.False(Apply(null, "unkeyed overwrite", replace: true));
        for (var index = 2; index <= ReasoningActivityProjection.MaximumRows; index++)
            Assert.True(Apply(index.ToString(System.Globalization.CultureInfo.InvariantCulture), "a row"));
        Assert.False(Apply("at capacity", "no extra row"));
        Assert.Equal(ReasoningActivityProjection.MaximumRows, rows.Count);

        bool Apply(string? id, string text, bool replace = false) =>
            ReasoningActivityProjection.Apply(rows, id, text, replace, allowAnonymousContinuation: true, "timestamp");
    }
}
