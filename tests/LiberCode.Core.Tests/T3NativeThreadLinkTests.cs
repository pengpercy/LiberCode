using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeThreadLinkTests
{
    [Theory]
    [InlineData("t3-thread://v1/mcp:1234", null, "mcp:1234")]
    [InlineData("t3-thread://v1/thread:delegated-task:mcp%3A1", null, "thread:delegated-task:mcp%3A1")]
    [InlineData("t3-thread://v2/env-1/thread:a/b%3A1", "env-1", "thread:a/b%3A1")]
    public void ParseKeepsIdsVerbatimWithoutOpeningAnEnvironment(string href, string? environment, string id) =>
        Assert.Equal(new NativeThreadLink(environment, id), NativeThreadLinks.Parse(href));

    [Theory]
    [InlineData("https://t3.codes")]
    [InlineData("t3-thread://v1/")]
    [InlineData("t3-thread://v1/ ")]
    [InlineData("t3-thread://v2/env-1")]
    [InlineData("t3-thread://v2/env-1/")]
    [InlineData("t3-thread://v2//chat-1")]
    [InlineData("https://app.t3.codes/threads/env-1/thread-1")]
    [InlineData("https://app.t3.codes/threads/env-1/thread-1?prompt=go")]
    [InlineData("file:///not-allowed")]
    public void RejectsOtherSchemesHostedAndMalformedReferences(string href) =>
        Assert.Null(NativeThreadLinks.Parse(href));

    [Fact]
    public void CandidatesTryLiteralBeforeOneDecodeAndNeverGuessAcrossEnvironments()
    {
        Assert.Equal(["provider%3A1", "provider:1"], NativeThreadLinks.LocalCandidates(new(null, "provider%3A1")));
        Assert.Equal(["a%3A1", "a:1"], NativeThreadLinks.LocalCandidates(new("local", "a%3A1")));
        Assert.Empty(NativeThreadLinks.LocalCandidates(new("there", "a%3A1")));
        Assert.Equal(["provider%253A1", "provider%3A1"], NativeThreadLinks.LocalCandidates(new(null, "provider%253A1")));
        Assert.Equal(["provider%FF"], NativeThreadLinks.LocalCandidates(new(null, "provider%FF")));
    }

    [Theory]
    [InlineData("[Project] Set up API key")]
    [InlineData(@"C:\*draft [x] snake\_case *em* C:\draft*notes*&copy;[x]")]
    [InlineData(@"C:\draft\")]
    [InlineData(@"C:\")]
    [InlineData(@"C:\*draft\")]
    public void NativeCopyPreservesVisibleTitleAndExactDestination(string title)
    {
        const string id = "thread:delegated-task:mcp%3A1";
        var link = Assert.IsType<string>(NativeThreadLinks.FormatLocal(id, title));
        Assert.True(TranscriptMarkdown.TryReadInlineLink(link, 0, out var token));
        Assert.Equal(link.Length, token.End);
        Assert.Equal(title, NativeThreadLinks.LabelText(token.Label));
        Assert.Equal(new NativeThreadLink("local", id), NativeThreadLinks.Parse(token.Destination));
    }

    [Theory]
    [InlineData(@"\*draft\* \[Data\] back\\slash", @"*draft* [Data] back\slash")]
    [InlineData("R&amp;D *notes* `v2`", "R&D notes v2")]
    [InlineData("# Plan", "# Plan")]
    [InlineData("![Logo](logo.png)", "Logo")]
    [InlineData("first\\\nsecond", "first second")]
    [InlineData(@"literal \&copy;", "literal &copy;")]
    public void LabelIsShownAsTextWithoutDoubleEscaping(string written, string label) =>
        Assert.Equal(label, NativeThreadLinks.LabelText(written));

    [Fact]
    public void SerializesExactTitlelessLocalAutolink()
    {
        const string id = "thread:delegated-task:mcp%3A1";
        var link = Assert.IsType<string>(NativeThreadLinks.FormatLocal(id));
        Assert.Equal("<t3-thread://v2/local/thread:delegated-task:mcp%3A1>", link);
        Assert.True(NativeThreadLinks.TryReadAutolink(link, 0, out var value, out var end));
        Assert.Equal(link.Length, end);
        Assert.Equal(new NativeThreadLink("local", id), value);
    }

    [Theory]
    [InlineData("```md\n<t3-thread://v2/local/t1>\n```\nAfter <t3-thread://v2/local/t1>")]
    [InlineData("> > ```md\n>> <t3-thread://v2/local/t1>\n>>```\n> > <t3-thread://v2/local/t1>")]
    [InlineData("> > > > > ```\n> > > > > <t3-thread://v2/local/t1> ```\n> > > > > ```\nAfter <t3-thread://v2/local/t1>")]
    [InlineData("> ```\n> > <t3-thread://v2/local/t1>\n> ```\nAfter <t3-thread://v2/local/t1>")]
    public void CodeFencesRemainInertEvenInsideQuotes(string markup) =>
        Assert.Equal([true, true, true, false], NativeThreadLinks.LiteralLines(TranscriptMarkdown.SplitLines(markup)));

    [Theory]
    [InlineData("    <t3-thread://v2/local/demo>", true)]
    [InlineData("\t<t3-thread://v2/local/demo>", true)]
    [InlineData(">     <t3-thread://v2/local/demo>", true)]
    [InlineData("Intro\n    <t3-thread://v2/local/demo>", false)]
    public void IndentationUsesLiteralBlockAndLazyParagraphBoundary(string markup, bool literal) =>
        Assert.Equal(literal, NativeThreadLinks.LiteralLines(TranscriptMarkdown.SplitLines(markup))[^1]);
}
