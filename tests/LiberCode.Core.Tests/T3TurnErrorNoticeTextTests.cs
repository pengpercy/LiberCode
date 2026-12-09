using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TurnErrorNoticeTextTests
{
    [Fact]
    public void ExtractsTheExactNestedVisibleMessageIncludingWhitespace()
    {
        const string error = " \n{\"error\":{\"message\":\"  This model is not supported with a ChatGPT account.\\nChoose another model.  \",\"code\":\"unsupported_model\"}}\t ";
        Assert.Equal("  This model is not supported with a ChatGPT account.\nChoose another model.  ",
            TurnErrorNoticeText.Display(error));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  plain error  ")]
    [InlineData("{broken json}")]
    [InlineData("{\"message\":\"different shape\"}")]
    [InlineData("{\"error\":{\"message\":42}}")]
    [InlineData("{\"error\":{\"message\":\" \\t \"}}")]
    public void UnknownOrBlankShapeKeepsTheOriginalDetail(string? raw) =>
        Assert.Equal(raw, TurnErrorNoticeText.Display(raw));

    [Fact]
    public void DoesNotParseAnOversizedEnvelope()
    {
        var raw = "{\"error\":{\"message\":\"Not projected\"},\"extra\":\"" + new string('x', 32_768) + "\"}";
        Assert.Same(raw, TurnErrorNoticeText.Display(raw));
    }
}
