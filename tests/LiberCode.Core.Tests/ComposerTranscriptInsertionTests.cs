using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerTranscriptInsertionTests
{
    // Frozen packages/client-runtime/src/voice-input/controller.test.ts:204–217.
    [Theory]
    [InlineData("코드를", 3, "검토해 주세요", "ko_KR", "코드를 검토해 주세요")]
    [InlineData("Änderungen", 0, "Weitere", "de_DE", "Weitere Änderungen")]
    [InlineData("修正キャッシュ", 7, "テストも", "ja-JP", "修正キャッシュテストも")]
    [InlineData("Keep end", 5, "more", "en", "Keep more end")]
    [InlineData("a🙂z", 3, "漢", "zh", "a🙂漢z")]
    [InlineData("left ", 4, "  speech ", "en", "left speech ")]
    public void InsertsTheAcceptedTranscriptWithoutReplacingDraftText(string text, int caret, string transcript,
        string locale, string expected)
    {
        Assert.True(ComposerTranscriptSpacing.TryInsert(text, caret, transcript, locale, out var result));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("a🙂z", 2, "speech")]
    [InlineData("draft", -1, "speech")]
    [InlineData("draft", 6, "speech")]
    [InlineData("draft", 2, " \t")]
    public void InvalidPositionsAndEmptyTranscriptsDoNotChangeTheDraft(string text, int caret, string transcript)
    {
        Assert.False(ComposerTranscriptSpacing.TryInsert(text, caret, transcript, "en", out var result));
        Assert.Equal(text, result);
    }
}
