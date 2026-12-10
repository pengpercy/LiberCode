using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ThreadTitleLiteralPresentationTests
{
    [Fact]
    public void LocalTitleBudgetNeverSplitsABoundaryEmojiOrAnAuthoredGrapheme()
    {
        var before = new string('t', 47);
        var inside = new string('t', 46);
        Assert.Equal(before + "…", Title(before + "🚀 tail"));
        Assert.Equal(inside + "🚀…", Title(inside + "🚀 tail"));
        Assert.Equal(before + "…", Title(before + "e\u0301 tail"));
    }

    [Fact]
    public void TheLocalTitleUsesOnlyAuthoredFirstLineAndDoesNotInterpretLinks()
    {
        const string authored = "See **HTTPS://synthetic.invalid/change/1**";
        Assert.Equal(authored, Title(authored + "  \r\nthis second line stays out"));
        Assert.Equal("Fix pairing", Title("Fix pairing"));
        Assert.Equal("fixture fallback", Title(""));
    }

    private static string Title(string text) => ThreadTitlePresentation.FromPrompt(text, "fixture fallback");
}
