using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ApprovalActionPresentationTests
{
    [Fact]
    public void FrozenHiddenCodePointsAreNamedWithoutChangingDrawnText()
    {
        var vectors = new[]
        {
            ("echo one\rtwo\r\n\tthree", "echo one⟦\\r⟧two⟦\\r⟧\n\tthree"),
            ("a\b\u001B[2K\u0000\u007F\u0085\u000B\u000C", "a⟦\\b⟧⟦\\e⟧[2K⟦U+0000⟧⟦U+007F⟧⟦U+0085⟧⟦U+000B⟧⟦U+000C⟧"),
            ("a\u2028b\u2029c\u202Ed\u2067e\u200Bf\u200Dg\U000E0072",
                "a⟦U+2028⟧b⟦U+2029⟧c⟦U+202E⟧d⟦U+2067⟧e⟦U+200B⟧f⟦U+200D⟧g⟦U+E0072⟧"),
            ("a\uFE00 a\U000E0100 é\u034F \u3164 a\u180B \u180E \u061C",
                "a⟦U+FE00⟧ a⟦U+E0100⟧ é⟦U+034F⟧ ⟦U+3164⟧ a⟦U+180B⟧ ⟦U+180E⟧ ⟦U+061C⟧"),
            ("\r", "⟦\\r⟧"),
            ("bad\uD800", "bad⟦U+D800⟧")
        };
        foreach (var (raw, expected) in vectors)
        {
            var display = ApprovalActionPresentation.Project(raw);
            Assert.Equal(expected, display.Head);
            Assert.True(display.HasEscapes);
            Assert.Empty(display.Tail);
            Assert.Equal(0, display.OmittedCodeUnits);
        }
    }

    [Fact]
    public void NormalUnicodeCombiningTextAndEmojiPresentationStayIntact()
    {
        const string raw = "git commit -m 'café é 漢字 نمی 👩‍💻 👩🏽‍💻 🏳️‍🌈 2️⃣ ☕︎'\n\tgit push";
        var display = ApprovalActionPresentation.Project(raw);
        Assert.Same(raw, display.Head);
        Assert.False(display.HasEscapes);
        Assert.Empty(display.Tail);
        Assert.Equal(0, display.OmittedCodeUnits);
        Assert.Equal(new ApprovalActionPresentation.Projection("", "", 0, false),
            ApprovalActionPresentation.Project(""));
    }

    [Fact]
    public void EmojiExceptionsCannotHideStandaloneJoinersOrSelectors()
    {
        const string raw = "a\u200Db 👩\u200Dx a\uFE0F 👩\u200D💻";
        Assert.Equal("a⟦U+200D⟧b 👩⟦U+200D⟧x a⟦U+FE0F⟧ 👩‍💻", ApprovalActionPresentation.Project(raw).Head);
        Assert.Equal("a⟦U+FE0E⟧ b⟦U+200C⟧ ⟦U+E0072⟧", ApprovalActionPresentation.Project("a\uFE0E b\u200C \U000E0072").Head);

        const string literal = @"C:\repo \r U+202E";
        Assert.Same(literal, ApprovalActionPresentation.Project(literal).Head);
        // Literal named spellings, literal delimiter pairs, then actual control
        // characters. Every opening/closing marker boundary remains reversible.
        const string mixed = "literal \\r U+202E ⟦\\r⟧ ⟦U+202E⟧ vs \r \u202E ⟦\r⟧";
        const string distinct = "literal \\r U+202E ⟦⟦\\r⟧⟧ ⟦⟦U+202E⟧⟧ vs ⟦\\r⟧ ⟦U+202E⟧ ⟦⟦⟦\\r⟧⟧⟧";
        Assert.Equal(distinct, ApprovalActionPresentation.Project(mixed).Head);
        Assert.Equal("⟦⟦⟧⟧", ApprovalActionPresentation.Project("⟦⟧").Head);
    }

    [Fact]
    public void ExpandedDisplayIsBoundedAndKeepsTheOriginalEnd()
    {
        var source = "start🙂" + new string('\u202E', 200_000) + "🙂end\r";
        var display = ApprovalActionPresentation.Project(source);
        Assert.True(display.Head.Length + display.Tail.Length <= 100_000);
        Assert.True(display.OmittedCodeUnits > 0);
        Assert.True(display.HasEscapes);
        Assert.StartsWith("start🙂", display.Head);
        Assert.EndsWith("🙂end⟦\\r⟧", display.Tail);
        Assert.Equal(-1, display.Head.IndexOf('\u202E'));
        Assert.Equal(-1, display.Tail.IndexOf('\u202E'));
    }

    [Fact]
    public void CutNeverSplitsASupplementaryCodePointOrRenderedName()
    {
        var raw = new string('a', 95_999) + "🙂" + new string('b', 5000) + "\r" + new string('c', 3999);
        var display = ApprovalActionPresentation.Project(raw);
        Assert.Equal(new string('a', 95_999), display.Head);
        Assert.Equal(new string('c', 3999), display.Tail);
        Assert.Equal(5003, display.OmittedCodeUnits);
        Assert.False(display.HasEscapes);

        var delimiters = new string('a', 95_999) + "⟦" + new string('b', 5000) + "⟧" + new string('c', 3999);
        display = ApprovalActionPresentation.Project(delimiters);
        Assert.Equal(new string('a', 95_999), display.Head);
        Assert.Equal(new string('c', 3999), display.Tail);
        Assert.Equal(5002, display.OmittedCodeUnits);
    }
}
