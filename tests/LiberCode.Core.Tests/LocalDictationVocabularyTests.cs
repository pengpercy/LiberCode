using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalDictationVocabularyTests
{
    [Fact]
    public void KeepsLiteralPunctuationAndUsesOnePassLongestOrdinalAlias()
    {
        LocalDictationWord[] words =
        [
            new("O'Reilly", ["\"Oh Really\""]),
            new("short", ["Oh"]),
            new("first plus suffix", ["hello"]),
            new("second", ["plus suffix"]),
        ];
        var loaded = Assert.IsType<LocalDictationWord[]>(LocalDictationVocabulary.Read(LocalDictationVocabulary.Write(words)));
        Assert.Equal("O'Reilly", loaded[0].Term);
        Assert.Equal(new[] { "\"Oh Really\"" }, loaded[0].Aliases);
        Assert.Equal("O'Reilly, short; first plus suffix / second; \"oh really\".",
            LocalDictationVocabulary.Apply("\"Oh Really\", Oh; hello / plus suffix; \"oh really\".", loaded));

        LocalDictationWord[] overlapping = [new("short", ["pick"]), new("long", ["pick the word"])];
        Assert.Equal("long; short.", LocalDictationVocabulary.Apply("pick the word; pick.", overlapping));
        Assert.Equal("", LocalDictationVocabulary.Apply("", words));
    }

    [Fact]
    public void DoesNotConsumeUnicodeWordNeighbors()
    {
        LocalDictationWord[] words = [new("TERM", ["hit"])];
        const string input = "\U00010400hit hit\U00010400 hit\u0301 _hit hit_ (hit) hit-";
        Assert.Equal("\U00010400hit hit\U00010400 hit\u0301 _hit hit_ (TERM) TERM-",
            LocalDictationVocabulary.Apply(input, words));
    }

    [Fact]
    public void RejectsAmbiguousMalformedAndOverBudgetSnapshotsWithoutPartialRewrite()
    {
        const string text = "valid hit";
        LocalDictationWord valid = new("OK", ["valid"]);
        LocalDictationWord[] ambiguous = [valid, new("one", ["hit"]), new("two", ["hit"])];
        LocalDictationWord[] shadowsCanonical = [valid, new("hit", []), new("other", ["hit"])];
        LocalDictationWord[] malformed = [valid, new("bad\nterm", ["hit"])];
        LocalDictationWord[] excessive = Enumerable.Range(0, LocalDictationVocabulary.MaxTerms + 1)
            .Select(i => new LocalDictationWord($"term{i}", i == 0 ? ["valid"] : [])).ToArray();
        foreach (var words in new[] { ambiguous, shadowsCanonical, malformed, excessive })
        {
            Assert.Null(LocalDictationVocabulary.Read(LocalDictationVocabulary.Write(words)));
            Assert.Equal(text, LocalDictationVocabulary.Apply(text, words));
        }
        Assert.Null(LocalDictationVocabulary.Read("[{\"term\":\"x\",\"term\":\"y\",\"aliases\":[]}]"));
        Assert.Null(LocalDictationVocabulary.Literal("\ud800"));
        Assert.Null(LocalDictationVocabulary.Literal("a\u200db"));
        Assert.Equal(text, LocalDictationVocabulary.Apply(text, []));
        var tooLarge = "valid " + new string('x', 65_536);
        Assert.Equal(tooLarge, LocalDictationVocabulary.Apply(tooLarge, [valid]));
    }
}
