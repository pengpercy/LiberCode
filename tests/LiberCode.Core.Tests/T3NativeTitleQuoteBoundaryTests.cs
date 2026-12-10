using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeTitleQuoteBoundaryTests
{
    // T3 textGenerationUtils.test.ts:6 unwraps the whole quoted model output.
    // LiberCode's corresponding local title comes from literal authored text,
    // not from a model output sanitization pipeline.
    [Theory]
    [InlineData("\"Fix login redirect\"")]
    [InlineData("Fix \"login\" redirect")]
    [InlineData("\"Fix login redirect")]
    public void LocalTitlePreservesWholeInternalAndUnmatchedQuotes(string title)
    {
        Assert.Equal(title, ThreadTitlePresentation.FromPrompt(title, "fixture fallback"));
    }
}
