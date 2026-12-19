using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PlanPreviewFenceProjectionTests
{
    [Fact]
    public void IndentedTypeScriptFenceGetsOnlyADisplayCloserAfterTheExactPrefix()
    {
        const string prefix = "  ```ts\r\n  const value = 1;";
        const string source = prefix + "\r\n  const later = 2;\r\n  ```\r\nAfter";
        var disclosure = new PlanProposalDisclosure(true, prefix.Length);
        Assert.Equal("  ```", disclosure.ClosingFenceForPrefix(source));
        Assert.Equal(prefix, source[..disclosure.PreviewLength]);
        Assert.EndsWith("  ```\r\nAfter", source);
    }

    [Fact]
    public void AlreadyClosedFenceDoesNotGetAnotherDisplayMarker()
    {
        const string prefix = "~~~~ts\nconst value = 1;\n~~~~\nVisible";
        const string source = prefix + "\nRest";
        Assert.Null(new PlanProposalDisclosure(true, prefix.Length).ClosingFenceForPrefix(source));
    }

    [Fact]
    public void PartialOpeningLineDoesNotAcquireFenceMeaning()
    {
        const string prefix = "Intro\n  ```ty";
        const string source = prefix + "pescript\nconst value = 1;\n```";
        Assert.Null(new PlanProposalDisclosure(true, prefix.Length).ClosingFenceForPrefix(source));
    }
}
