using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeCodeLanguageAliasesTests
{
    // Native highlighter subset of the frozen T3 code-language picker alias case.
    [Theory]
    [InlineData("ts", "typescript", "interface Fixture { value: number }", "interface", MarkdownCodeTone.Keyword)]
    [InlineData("TS", "typescript", "const value: number = 42", "number", MarkdownCodeTone.Type)]
    [InlineData("yml", "yaml", "name: Ada\ncount: 37", "name", MarkdownCodeTone.Name)]
    [InlineData("YML", "yaml", "# comment\nactive: true", "# comment", MarkdownCodeTone.Comment)]
    public void FenceAliasesReuseTheCanonicalHighlightSpans(
        string alias, string canonical, string source, string token, MarkdownCodeTone tone)
    {
        var spans = MarkdownCodeHighlight.Tokenize(alias, source).ToArray();
        Assert.Equal(MarkdownCodeHighlight.Tokenize(canonical, source).ToArray(), spans);
        Assert.Contains(spans, span => span.Tone == tone && source.AsSpan(span.Start, span.Length).SequenceEqual(token));
    }

    [Fact]
    public void UppercaseTxtMatchesThePlainFenceEvenForHighlightableSource()
    {
        const string source = "const value = 37;\nname: Ada";
        Assert.NotEmpty(MarkdownCodeHighlight.Tokenize("typescript", source));
        Assert.NotEmpty(MarkdownCodeHighlight.Tokenize("yaml", source));
        Assert.Empty(MarkdownCodeHighlight.Tokenize("", source));
        Assert.Empty(MarkdownCodeHighlight.Tokenize("TXT", source));
    }
}
