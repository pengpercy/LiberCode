using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeTranscriptSpacingTests
{
    [Theory]
    [InlineData("Hello", "world", "Hello world")]
    [InlineData("你好", "世界", "你好世界")]
    [InlineData("修正キャッシュ", "テストも", "修正キャッシュテストも")]
    [InlineData("方案", "API", "方案API")]
    [InlineData("API", "方案", "API方案")]
    [InlineData("扩展𠮷", "字", "扩展𠮷字")]
    [InlineData("e\u0301", "texte", "e\u0301 texte")]
    [InlineData("코드를", "검토해 주세요", "코드를 검토해 주세요")]
    [InlineData("你好 ", "世界", "你好 世界")]
    [InlineData("hello", " world", "hello world")]
    [InlineData("hello\n", "世界", "hello\n世界")]
    [InlineData("", "hello", "hello")]
    [InlineData("hello", "", "hello")]
    public void PreservesExplicitWhitespaceAndOnlyAddsNeededBoundarySpacing(string draft, string transcript, string expected) =>
        Assert.Equal(expected, ComposerTranscriptSpacing.Append(draft, transcript));
}
