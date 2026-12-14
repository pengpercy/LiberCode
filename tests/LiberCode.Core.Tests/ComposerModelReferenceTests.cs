using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerModelReferenceTests
{
    // Frozen packages/client-runtime/src/composerModelMentions.test.ts:84.
    [Theory]
    [InlineData("(model:codex/gpt-6.1).", "gpt-6.1")]
    [InlineData("(model:codex/GPT-6.1-Sol[1m]).", "GPT-6.1-Sol[1m]")]
    public void KeepsModelBracketsSeparateFromProse(string text, string slug)
    {
        Assert.True(ComposerModelReference.TryRead(text, 1, out var match));
        Assert.Equal("codex", text[match.InstanceStart..(match.ModelStart - 1)]);
        Assert.Equal(slug, text[match.ModelStart..match.End]);
        Assert.Equal(").", text[match.End..]);
        Assert.Equal(text[1..match.End], ComposerModelReference.Format("codex", slug));
    }

    [Fact]
    public void ReadsBothFormattedReferencesWithExactProseOffsets()
    {
        var text = $"use {ComposerModelReference.Format("opencode", "anthropic/opus")}, then model:codex/gpt-5.4.";
        foreach (var (start, end, instance, slug) in new[]
        {
            (4, 33, "opencode", "anthropic/opus"),
            (40, 59, "codex", "gpt-5.4")
        })
        {
            Assert.True(ComposerModelReference.TryRead(text, start, out var match));
            Assert.Equal(end, match.End);
            Assert.Equal(instance, text[match.InstanceStart..(match.ModelStart - 1)]);
            Assert.Equal(slug, text[match.ModelStart..end]);
            Assert.Equal($"model:{instance}/{slug}", text[start..end]);
        }
    }

    [Theory]
    [InlineData("mymodel:codex/gpt-6.1", 2)]
    [InlineData("https://example.test/model:codex/gpt-6.1", 21)]
    [InlineData("model:codex/gpt[1m", 0)]
    [InlineData("model:codex/gpt[(1m])", 0)]
    [InlineData("model:codex/gpt[]", 0)]
    [InlineData("model:codex/gpt[1m](/path):evil", 0)]
    [InlineData("model:9codex/gpt[1m]", 0)]
    [InlineData("model:codex/).", 0)]
    public void DoesNotInterpretMalformedTokensAsShorterModels(string text, int start) =>
        Assert.False(ComposerModelReference.TryRead(text, start, out _));

    [Fact]
    public void BoundsTheTokenAndRejectsMalformedCatalogSlugs()
    {
        var largest = new string('x', 252) + "[1m]";
        Assert.NotNull(ComposerModelReference.Format("local", largest));
        Assert.True(ComposerModelReference.TryRead("(model:local/" + largest + ").", 1, out var match));
        Assert.Equal(13 + largest.Length, match.End);
        Assert.Null(ComposerModelReference.Format("local", "gpt[1m"));
        Assert.Null(ComposerModelReference.Format("local", "gpt[1m]]"));
        Assert.Null(ComposerModelReference.Format("local", "gpt[foo][ ]"));
        Assert.Null(ComposerModelReference.Format("local", "gpt[1m]."));
        Assert.False(ComposerModelReference.TryRead("model:local/" + largest + "more", 0, out _));
        Assert.False(ComposerModelReference.TryRead("model:local/gpt" + new string('[', 300), 0, out _));
        foreach (var punctuation in new[] { ";next", ":next", "!next", "?next", ")next", "]next" })
        {
            const string token = "model:local/gpt[1m]";
            var prose = token + punctuation;
            Assert.True(ComposerModelReference.TryRead(prose, 0, out var bounded));
            Assert.Equal(token.Length, bounded.End);
            Assert.Equal(punctuation, prose[bounded.End..]);
        }
        Assert.False(ComposerModelReference.TryRead("model:" + new string('a', 129) + "/gpt", 0, out _));
    }
}
