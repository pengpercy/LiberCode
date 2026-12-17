using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AssistantCitationPassagesTests
{
    [Fact]
    public void FrozenPassagesKeepExactNormalizedUtf16Offsets()
    {
        const string source = "First paragraph here.\n\nSecond paragraph\nwith a line break.\n\n   \n\nThird.";
        Assert.True(AssistantCitationPassages.TryExtract(source, out var found));
        Assert.Equal(new AssistantCitationPassage[]
        {
            new("First paragraph here.", 0, 21),
            new("Second paragraph\nwith a line break.", 23, 58),
            new("Third.", 65, 71)
        }, found.ToArray());
        Assert.All(found, p => Assert.Equal(p.Text, source[p.Start..p.End]));
    }

    [Fact]
    public void RepeatedPassagesHaveSeparateOffsetsAfterCrLfNormalization()
    {
        const string raw = "  Same 🚀\r\n  line \t\r\n\r\n Same 🚀\r\n\r\n Same 🚀 ";
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(AssistantCitationPassages.TryExtract(raw, out var found));
        Assert.Equal(new AssistantCitationPassage[]
        {
            new("Same 🚀\n  line", 2, 16), new("Same 🚀", 21, 28), new("Same 🚀", 31, 38)
        }, found.ToArray());
        Assert.All(found, p => Assert.Equal(p.Text, normalized[p.Start..p.End]));
    }

    [Fact]
    public void RejectsOversizedAndMalformedInputWithoutOfferingPartialResults()
    {
        Assert.True(AssistantCitationPassages.TryExtract(" \t\r\n\r\n\t", out var empty));
        Assert.Empty(empty);
        Assert.False(AssistantCitationPassages.TryExtract(new string('a', 120_001), out var tooLong));
        Assert.Empty(tooLong);
        Assert.False(AssistantCitationPassages.TryExtract(string.Join("\n\n", Enumerable.Repeat("x", 257)), out var tooMany));
        Assert.Empty(tooMany);
        Assert.False(AssistantCitationPassages.TryExtract("first\n\na\uD800", out var malformed));
        Assert.Empty(malformed);
    }

    [Fact]
    public void ClampsAQuotedPassageWithoutSplittingASurrogatePair()
    {
        var source = new string('a', 7999) + "🚀z\n\nLast.";
        Assert.True(AssistantCitationPassages.TryExtract(source, out var found));
        Assert.Equal(2, found.Count);
        Assert.Equal((0, 7999), (found[0].Start, found[0].End));
        Assert.Equal("Last.", found[1].Text);
        Assert.All(found, p => Assert.Equal(p.Text, source[p.Start..p.End]));
    }
}
