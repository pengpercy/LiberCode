using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProposedPlanTextTests
{
    private const string Tick = "\u0060";
    private const string Fence = Tick + Tick + Tick;

    [Theory]
    [InlineData(Fence + "bash", "~~~", Fence)]
    [InlineData("~~~bash", Fence, "~~~")]
    [InlineData(Fence + Tick + "bash", Fence, Fence + Tick)]
    [InlineData(Fence + "html", "<!--", Fence)]
    [InlineData(Fence + "md", Fence + "\u00a0", Fence + " \t")]
    [InlineData(Fence + "md\u2028", "example", Fence)]
    public void PlanTitleMustBeOutsideTheCodeFence(string open, string inner, string close)
    {
        var code = $"{open}\n# Back up database\n{inner}\n# Still code\n{close}\n";
        Assert.Equal(new ProviderPlanDisplay("Real Plan Title", code + "\n"),
            ProviderPlanDisplay.Analyze(code + "\n## Real Plan Title\n"));
    }

    [Fact]
    public void OpenFenceIndentedCodeAndCommentDoNotSupplyTheProposalTitle()
    {
        var unfinished = Fence + "bash\n# Back up database\n";
        Assert.Equal(new ProviderPlanDisplay(null, unfinished), ProviderPlanDisplay.Analyze(unfinished));
        const string preceding = "\t# Back up database\n\n<!--\n# Hidden title\n-->\n";
        Assert.Equal(new ProviderPlanDisplay("Real Plan Title", preceding),
            ProviderPlanDisplay.Analyze(preceding + "## Real Plan Title"));
    }

    [Fact]
    public void OnlyTheImmediateSummaryHeadingIsRemovedFromTheNativeVisibleBody()
    {
        Assert.Equal(new ProviderPlanDisplay("My Plan", "Body text"),
            ProviderPlanDisplay.Analyze("\r\n# My Plan\r\n\r\n## Summary\r\n\r\nBody text"));
        const string body = "Steps first\r\n\r\n## Summary\r\nOne detail  \r\n";
        Assert.Equal(new ProviderPlanDisplay("My Plan", body),
            ProviderPlanDisplay.Analyze("\uFEFF# My Plan\r\n\r\n" + body));
    }
}
