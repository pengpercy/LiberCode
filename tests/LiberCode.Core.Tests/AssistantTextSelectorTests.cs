using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AssistantTextSelectorTests
{
    [Fact]
    public void ShiftedUniqueQuote()
    {
        var selector = new AssistantTextSelector("selected text", 11, 24, "Before the ", " after.");
        Assert.Equal((34, 47), selector.Find("An inserted paragraph. Before the selected text after."));
    }

    [Fact]
    public void RepeatedQuoteNeedsBothContextSides()
    {
        var selector = new AssistantTextSelector("quote", 5, 10, "left ", " two");
        Assert.Equal((38, 43), selector.Find("left quote one; other quote two; left quote two"));
    }

    [Fact]
    public void SavedPositionDoesNotResolveAmbiguity()
    {
        var selector = new AssistantTextSelector("quote", 0, 5, "", "");
        Assert.Null(selector.Find("quote / quote"));
        Assert.Null(new AssistantTextSelector("aa", 0, 2, "", "").Find("aaa"));
        Assert.Null(new AssistantTextSelector("x", 1, 2, "a", "b").Find("axb axb"));
    }

    [Fact]
    public void MultilineCodeRelocatesAcrossIndentationAndLineEndings()
    {
        const string quote = "if (ready) {\r\n    run();\r\n}";
        const string current = "Example:\nif (ready) {\n\trun();\n}\nDone.";
        var selector = new AssistantTextSelector(quote, 0, 21, "Example:\n", "\nDone.");
        Assert.Equal((9, 30), selector.Find(current));
        var raw = selector.LocateSelection(current)!.Value;
        Assert.Equal("if (ready) {\n\trun();\n}", current[raw.Start..raw.End]);
    }

    [Fact]
    public void CaptureKeepsRawWhitespaceAndDoesNotExpandPartialSpaceRuns()
    {
        const string text = "Before \n  quote\t \n after";
        var selector = AssistantTextSelector.Capture(text, "Before \n".Length, "Before \n  quote\t".Length);
        Assert.Equal(new AssistantTextSelector("  quote\t", 6, 13, "Before", "after"), selector);
        var range = selector!.LocateSelection(text)!.Value;
        Assert.Equal("  quote\t", text[range.Start..range.End]);
        Assert.Null(AssistantTextSelector.Capture(" \t\n", 0, 3));
    }

    [Fact]
    public void ContextNeverSplitsPairsAndStaleOrOversizedSelectionsAreRejected()
    {
        var side = new string('x', 31);
        var text = "😀" + side + "🚀" + side + "😀";
        Assert.Equal(new AssistantTextSelector("🚀", 33, 35, side, side), AssistantTextSelector.Capture(text, 33, 35));
        Assert.Null(AssistantTextSelector.Capture(text, 34, 35));
        Assert.Null(AssistantTextSelector.Capture(text, 33, 34));
        Assert.Null(AssistantTextSelector.Capture(text, 33, 500));
        var large = new string('x', AssistantTextSelector.BlockLimit + 1);
        Assert.Null(AssistantTextSelector.Capture(large, 0, 1));
        var selector = AssistantTextSelector.Capture("a quote", 2, 7)!;
        Assert.Null(selector.LocateSelection(large));
        Assert.Null(selector.LocateSelection("changed"));
    }

    [Fact]
    public void NearEndAtBlockLimitDoesNotAllocateNormalizedCopiesOfPlainParagraphs()
    {
        const int limit = 32 * 1024;
        Assert.Equal(limit, AssistantTextSelector.BlockLimit);
        var text = new string('x', limit - 6) + " quote";
        var warm = AssistantTextSelector.Capture(text, limit - 5, limit)!;
        Assert.Equal((limit - 5, limit), warm.LocateSelection(text));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var selector = AssistantTextSelector.Capture(text, limit - 5, limit)!;
        var result = selector.LocateSelection(text);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal((limit - 5, limit), result);
        Assert.InRange(allocated, 0, 16 * 1024);
        Assert.Null(selector.LocateSelection(text + "!"));
        Assert.Null(AssistantTextSelector.Capture(text + "!", limit - 5, limit));
    }
}
