using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class NativePlanSetextPresentationTests
{
    [Theory]
    [InlineData("\n", "====", "----")]
    [InlineData("\r\n", "----", "====")]
    [InlineData("\r", "====", "----")]
    public void APlainSetextTitleAndImmediateSummaryAreProjectedWithoutRewritingBody(
        string newline, string titleUnderline, string summaryUnderline)
    {
        var body = "First step  " + newline + newline + "Later heading" + newline + "----" + newline + "Last step";
        var raw = "\uFEFF" + string.Join(newline,
            "", "Release plan", titleUnderline, "", "Summary", summaryUnderline, "", body);
        Assert.Equal(new ProviderPlanDisplay("Release plan", body), ProviderPlanDisplay.Analyze(raw));
    }

    [Theory]
    [InlineData("> Quoted title\n> ---\n", "> Quoted title\n> ---\n")]
    [InlineData("1. List item\n---\n", "1. List item\n---\n")]
    [InlineData("    Indented title\n    ---\n", "    Indented title\n    ---\n")]
    public void AQuoteListItemOrCodeIsNotAStandalonePlanTitle(string raw, string expectedBody) =>
        Assert.Equal(new ProviderPlanDisplay(null, expectedBody), ProviderPlanDisplay.Analyze(raw));
}
