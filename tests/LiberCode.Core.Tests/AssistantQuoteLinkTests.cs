using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class AssistantQuoteLinkTests
{
    private const string Legacy = "t3-citation://v1/a/b/c?text=A+quote+%26+a+newline.%0A&start=0&end=21&prefix=&suffix=+Next.";

    [Fact]
    public void LegacyBytesWithoutCommentAreUnchanged()
    {
        var link = new AssistantQuoteLink("a", "b", "c", new("A quote & a newline.\n", 0, 21, "", " Next."));
        Assert.Equal(link, AssistantQuoteLink.ParseHref(Legacy));
        Assert.Equal(Legacy, link.FormatHref());
        Assert.Equal(Legacy, AssistantQuoteLink.Parse(link.Serialize())!.FormatHref());
        Assert.Equal("[Assistant quote](" + Legacy + ")", link.Serialize());
    }

    [Fact]
    public void MultilineCitationRoundTripRelocatesSecondOccurrence()
    {
        const string quote = "selected\r\n  code 🚀";
        var prefix = new string('x', 31);
        var suffix = new string('y', 31);
        var text = $"{quote} elsewhere\n😀{prefix}{quote}{suffix}🚀";
        var rawStart = text.LastIndexOf(quote, StringComparison.Ordinal);
        var captured = AssistantTextSelector.Capture(text, rawStart, rawStart + quote.Length);
        var start = "selected code 🚀 elsewhere 😀".Length + prefix.Length;
        var end = start + "selected code 🚀".Length;
        Assert.Equal(new AssistantTextSelector(quote, start, end, prefix, suffix), captured);
        var link = new AssistantQuoteLink("environment", "thread", "assistant", captured!);
        var parsed = AssistantQuoteLink.ParseHref(link.FormatHref()!);
        Assert.Equal(link, parsed);
        Assert.Equal((start, end), parsed!.Selector.Find(text));
        const string inserted = "Inserted paragraph.\n";
        Assert.Equal((inserted.Length + start, inserted.Length + end), parsed.Selector.Find(inserted + text));
        var local = link with { EnvironmentId = "local" };
        Assert.Equal((inserted.Length + rawStart, inserted.Length + rawStart + quote.Length),
            AssistantQuoteLink.Parse(local.Serialize())!.LocateLocal("thread", "assistant", inserted + text));
    }

    [Fact]
    public void DecodesPathOnceAndUsesFormEncodingOnlyInTheQuery()
    {
        const string quote = "a+b *~ &/日本語";
        var link = new AssistantQuoteLink("local", "t%2F/a+", "m?1", new(quote, 0, quote.Length, "", ""));
        var marker = link.Serialize();
        Assert.Equal("[Assistant quote](t3-citation://v1/local/t%252F%2Fa%2B/m%3F1?text=a%2Bb+*%7E+%26%2F%E6%97%A5%E6%9C%AC%E8%AA%9E&start=0&end=12&prefix=&suffix=)", marker);
        Assert.Equal(link, AssistantQuoteLink.Parse(marker));
        Assert.Null(link.LocateLocal("t//a+", "m?1", quote));
        Assert.Null(link.LocateLocal("t%2F/a+", "m?1", quote + " " + quote));
        Assert.Null(link.LocateLocal("t%2F/a+", "m?1", quote.Replace(" ", "\t")));
    }

    [Fact]
    public void RejectsUnsupportedOrMalformedClipboardData()
    {
        foreach (var bad in new[] { Legacy + "#x", Legacy + "&comment=other", Legacy + "&text=a",
            Legacy.Replace("A+quote", "A%20quote"), Legacy.Replace("+Next.", "%FF"),
            Legacy.Replace("end=21", "end=20"), Legacy.Replace("end=21", "end=2147483648"),
            Legacy.Replace("v1/", "v2/"), Legacy.Replace("/b/", "//"), Legacy.Replace("+Next.", new string('x', 33)) })
            Assert.Null(AssistantQuoteLink.ParseHref(bad));
        Assert.Null(AssistantQuoteLink.Parse(Legacy));
        Assert.Null(AssistantQuoteLink.Parse(new string('a', 200_000)));
        var good = AssistantQuoteLink.ParseHref(Legacy)!;
        Assert.Null((good with { ThreadId = "\uD800" }).FormatHref());
        Assert.Null((good with { MessageId = new string('x', 4097) }).FormatHref());
        Assert.Null((good with { Selector = new(new string('x', 8001), 0, 8001, "", "") }).Serialize());
    }
}
